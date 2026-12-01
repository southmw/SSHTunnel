using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using SSHTunnel.Models;
using SSHTunnel.ViewModels;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace SSHTunnel.Services;

/// <summary>
/// Tray icon, context menu and balloon notifications (docs/design.md §6.1).
/// WinForms types stay inside this file (aliased) so they never clash with WPF names.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private const int MaxTooltipLength = 127;

    private readonly MainViewModel _viewModel;
    private readonly Action _showWindow;
    private readonly Func<bool> _isWindowVisible;
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly Dictionary<ConnectionStatusKind, Drawing.Icon> _icons = new();
    private readonly WinForms.ToolStripMenuItem _connectItem;
    private readonly WinForms.ToolStripMenuItem _disconnectItem;
    private readonly WinForms.ToolStripMenuItem _clientsItem;
    private bool _hiddenHintShown;

    public TrayIconService(MainViewModel viewModel, Action showWindow, Action exit, Func<bool> isWindowVisible)
    {
        _viewModel = viewModel;
        _showWindow = showWindow;
        _isWindowVisible = isWindowVisible;

        _connectItem = new WinForms.ToolStripMenuItem("연결", null, (_, _) => Execute(_viewModel.ConnectCommand));
        _disconnectItem = new WinForms.ToolStripMenuItem("연결 해제", null, (_, _) => Execute(_viewModel.DisconnectCommand));
        _clientsItem = new WinForms.ToolStripMenuItem("클라이언트 열기");

        var openItem = new WinForms.ToolStripMenuItem("열기", null, (_, _) => _showWindow()) { Font = BoldMenuFont() };
        var menu = new WinForms.ContextMenuStrip();
        menu.Items.AddRange(
        [
            openItem,
            new WinForms.ToolStripSeparator(),
            _connectItem,
            _disconnectItem,
            _clientsItem,
            new WinForms.ToolStripSeparator(),
            new WinForms.ToolStripMenuItem("종료", null, (_, _) => exit()),
        ]);
        menu.Opening += (_, _) => RefreshMenu();

        _notifyIcon = new WinForms.NotifyIcon { ContextMenuStrip = menu, Visible = true };
        _notifyIcon.DoubleClick += (_, _) => _showWindow();
        _notifyIcon.BalloonTipClicked += (_, _) => _showWindow();

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.Notification += OnNotification;
        UpdateIcon();
    }

    /// <summary>Once per run, explain that closing the window did not exit the app.</summary>
    public void ShowHiddenHint()
    {
        if (_hiddenHintShown)
        {
            return;
        }

        _hiddenHintShown = true;
        ShowBalloon("SSHTunnel이 트레이에서 계속 실행 중입니다. 종료하려면 트레이 메뉴의 [종료]를 누르세요.");
    }

    public void Dispose()
    {
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel.Notification -= OnNotification;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        foreach (var icon in _icons.Values)
        {
            icon.Dispose();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.StatusKind) or nameof(MainViewModel.StatusText))
        {
            UpdateIcon();
        }
    }

    private void OnNotification(string message)
    {
        // While the window is visible, the header and log already say this.
        if (!_isWindowVisible())
        {
            ShowBalloon(message);
        }
    }

    private void ShowBalloon(string message) =>
        _notifyIcon.ShowBalloonTip(5000, "SSHTunnel", message, WinForms.ToolTipIcon.None);

    private void UpdateIcon()
    {
        var kind = _viewModel.StatusKind;
        if (!_icons.TryGetValue(kind, out var icon))
        {
            icon = CreateStatusIcon(kind);
            _icons[kind] = icon;
        }

        _notifyIcon.Icon = icon;

        var profile = _viewModel.SelectedProfile;
        var detail = _viewModel.State == SessionState.Connected && profile is not null
            ? $"{_viewModel.StatusText} ({profile.Subtitle})"
            : _viewModel.StatusText;
        var text = $"SSHTunnel - {detail}";
        _notifyIcon.Text = text.Length > MaxTooltipLength ? text[..MaxTooltipLength] : text;
    }

    private void RefreshMenu()
    {
        _connectItem.Enabled = _viewModel.ConnectCommand.CanExecute(null);
        _disconnectItem.Enabled = _viewModel.DisconnectCommand.CanExecute(null);

        _clientsItem.DropDownItems.Clear();
        var tunnels = _viewModel.SelectedProfile?.Tunnels.Where(t => t.IsActive && t.Type != TunnelType.Remote).ToList() ?? [];
        foreach (var rule in tunnels)
        {
            _clientsItem.DropDownItems.Add(new WinForms.ToolStripMenuItem(rule.Summary, null, (_, _) => _viewModel.LaunchClientCommand.Execute(rule)));
        }

        _clientsItem.Enabled = tunnels.Count > 0;
    }

    private static void Execute(System.Windows.Input.ICommand command)
    {
        if (command.CanExecute(null))
        {
            command.Execute(null);
        }
    }

    private static Drawing.Font BoldMenuFont() => new(WinForms.SystemInformation.MenuFont, Drawing.FontStyle.Bold);

    /// <summary>App icon with a status dot in the bottom-right corner (§6.1, §6.2).</summary>
    private static Drawing.Icon CreateStatusIcon(ConnectionStatusKind kind)
    {
        var size = WinForms.SystemInformation.SmallIconSize;
        var resource = Application.GetResourceStream(new Uri("pack://application:,,,/SSHTunnel;component/Assets/app.ico"))
                       ?? throw new InvalidOperationException("app.ico resource is missing.");
        using var stream = resource.Stream;
        using var baseIcon = new Drawing.Icon(stream, size);
        using var bitmap = new Drawing.Bitmap(size.Width, size.Height);
        using (var g = Drawing.Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.DrawIcon(baseIcon, new Drawing.Rectangle(Drawing.Point.Empty, size));

            var dot = (int)Math.Round(size.Width * 0.5);
            var rect = new Drawing.Rectangle(size.Width - dot, size.Height - dot, dot - 1, dot - 1);
            using var fill = new Drawing.SolidBrush(kind switch
            {
                ConnectionStatusKind.Connected => Drawing.Color.FromArgb(0x6C, 0xCB, 0x5F),
                ConnectionStatusKind.Connecting => Drawing.Color.FromArgb(0xFC, 0xE1, 0x00),
                ConnectionStatusKind.Partial or ConnectionStatusKind.Reconnecting => Drawing.Color.FromArgb(0xF7, 0xA3, 0x5C),
                _ => Drawing.Color.FromArgb(0x9E, 0x9E, 0x9E),
            });
            using var outline = new Drawing.Pen(Drawing.Color.FromArgb(0x1E, 0x1E, 0x1E), Math.Max(1f, size.Width / 16f));
            g.FillEllipse(fill, rect);
            g.DrawEllipse(outline, rect);
        }

        var handle = bitmap.GetHicon();
        try
        {
            return (Drawing.Icon)Drawing.Icon.FromHandle(handle).Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr handle);
}
