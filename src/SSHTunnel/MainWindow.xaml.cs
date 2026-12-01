using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using SSHTunnel.Models;
using SSHTunnel.Services;
using SSHTunnel.ViewModels;
using SSHTunnel.Views;
using Wpf.Ui.Controls;
using TextBlock = System.Windows.Controls.TextBlock;

namespace SSHTunnel;

public partial class MainWindow : FluentWindow, IDialogService
{
    private const double DefaultLogHeight = 220;

    /// <summary>Expander header + [복사]/[지우기] + a few log lines + bottom margin.</summary>
    private const double MinExpandedLogHeight = 160;

    /// <summary>Collapsed log row: expander header + bottom margin.</summary>
    private const double CollapsedLogHeight = 56;

    private readonly ThemeService _themeService = new();

    private readonly double _collapsedMinHeight;

    /// <summary>ContentDialogHost shows one dialog at a time; queue the rest (e.g. host key prompt vs. error).</summary>
    private readonly SemaphoreSlim _dialogGate = new(1, 1);

    private double _logHeight = DefaultLogHeight;
    private bool _allowClose;

    public MainWindow(string? dataDirectory = null)
    {
        InitializeComponent();
        _collapsedMinHeight = MinHeight;
        ViewModel = new MainViewModel(this, dataDirectory);
        DataContext = ViewModel;

        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        Loaded += (_, _) => _themeService.Apply(ViewModel.Theme, this);
    }

    public MainViewModel ViewModel { get; }

    /// <summary>Raised when the close button hid the window to the tray instead of exiting (§6.1).</summary>
    public event Action? HiddenToTray;

    /// <summary>Lets the next Close() really close the window (tray [Exit]).</summary>
    public void PrepareForExit() => _allowClose = true;

    /// <summary>Shows, restores and activates the window (tray double-click, second instance, dialogs).</summary>
    public void BringToFront()
    {
        if (!IsVisible)
        {
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            // X hides to the tray; tunnels keep running (R5).
            e.Cancel = true;
            Hide();
            HiddenToTray?.Invoke();
            return;
        }

        base.OnClosing(e);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.Theme) && IsLoaded)
        {
            _themeService.Apply(ViewModel.Theme, this);
        }
    }

    // ---------- Header / tunnel list ----------
    private void OnSettingsButtonClick(object sender, RoutedEventArgs e) => OpenContextMenu((FrameworkElement)sender);

    private void OnTunnelMenuButtonClick(object sender, RoutedEventArgs e) => OpenContextMenu((FrameworkElement)sender);

    private static void OpenContextMenu(FrameworkElement owner)
    {
        if (owner.ContextMenu is { } menu)
        {
            menu.PlacementTarget = owner;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        }
    }

    private void OnTunnelGridDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // Only rows, not the header or the empty area.
        if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(TunnelGrid, source) is DataGridRow row &&
            row.Item is TunnelRule rule && ViewModel.EditTunnelCommand.CanExecute(rule))
        {
            ViewModel.EditTunnelCommand.Execute(rule);
        }
    }

    // ---------- Log ----------
    /// <summary>
    /// Expanded, the body and log rows are both star rows with a MinHeight, so the grid itself keeps either from
    /// squeezing the other (window resize and splitter drag alike). A fixed-height log row used to clip the tunnel list.
    /// The star weights start from the remembered log height.
    /// </summary>
    private void OnLogExpanded(object sender, RoutedEventArgs e)
    {
        // Measured while still collapsed, so the grid fits the window and its heights are real.
        var rows = RootGrid.RowDefinitions;
        var space = rows[2].ActualHeight + rows[4].ActualHeight - LogSplitter.Height;
        var log = Math.Clamp(_logHeight, MinExpandedLogHeight, Math.Max(MinExpandedLogHeight, space - BodyRow.MinHeight));

        // The expanded log needs extra room; raising MinHeight grows a window that is too short for both.
        MinHeight = _collapsedMinHeight + (MinExpandedLogHeight - CollapsedLogHeight);
        LogRow.MinHeight = MinExpandedLogHeight;
        BodyRow.Height = new GridLength(Math.Max(1, space - log), GridUnitType.Star);
        LogRow.Height = new GridLength(log, GridUnitType.Star);
        LogSplitter.Visibility = Visibility.Visible;
        LogBox.ScrollToEnd();
    }

    private void OnLogCollapsed(object sender, RoutedEventArgs e)
    {
        if (LogRow.ActualHeight >= MinExpandedLogHeight)
        {
            _logHeight = LogRow.ActualHeight;
        }

        LogRow.MinHeight = 0;
        LogRow.Height = GridLength.Auto;
        BodyRow.Height = new GridLength(1, GridUnitType.Star);
        LogSplitter.Visibility = Visibility.Collapsed;
        MinHeight = _collapsedMinHeight;
    }

    private void OnLogTextChanged(object sender, TextChangedEventArgs e) => LogBox.ScrollToEnd();

    // ---------- IDialogService ----------
    public bool ConfirmHostKey(HostKeyCheck check) => RunOnUiAndWait(async () =>
    {
        var changed = check.PreviousFingerprint is not null;
        var text = changed
            ? "경고: 서버의 호스트 키가 이전과 다릅니다!\n\n" +
              "서버를 재설치했거나 SSH 호스트 키를 다시 만들었다면 정상이지만, 그렇지 않다면 중간자 공격일 수 있습니다.\n\n" +
              $"호스트: {check.Host}\n키 종류: {check.KeyType}\n" +
              $"이전 지문: SHA256:{check.PreviousFingerprint}\n새 지문:   SHA256:{check.Fingerprint}\n\n" +
              "새 키를 신뢰하고 계속 접속할까요?"
            : "처음 접속하는 서버입니다. 서버의 호스트 키 지문을 확인하세요.\n\n" +
              $"호스트: {check.Host}\n키 종류: {check.KeyType}\n지문: SHA256:{check.Fingerprint}\n\n" +
              "서버에서 'ssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub'로 확인할 수 있습니다.\n\n" +
              "이 서버를 신뢰하고 접속할까요?";

        // Default button is Close (= reject) so Enter never trusts a key by accident (§5.2).
        var result = await ShowDialogAsync(new ContentDialog(DialogHost)
        {
            Title = changed ? "호스트 키 변경 경고" : "호스트 키 확인",
            Content = CreateDialogText(text, monospace: true),
            PrimaryButtonText = changed ? "새 키 신뢰" : "신뢰하고 연결",
            PrimaryButtonAppearance = changed ? ControlAppearance.Danger : ControlAppearance.Primary,
            CloseButtonText = "취소",
            DefaultButton = ContentDialogButton.Close,
        });
        return result == ContentDialogResult.Primary;
    });

    public async Task<bool> ConfirmAsync(string title, string message, string confirmText)
    {
        var result = await ShowDialogAsync(new ContentDialog(DialogHost)
        {
            Title = title,
            Content = CreateDialogText(message),
            PrimaryButtonText = confirmText,
            PrimaryButtonAppearance = ControlAppearance.Danger,
            CloseButtonText = "취소",
            DefaultButton = ContentDialogButton.Close,
        });
        return result == ContentDialogResult.Primary;
    }

    public Task ShowErrorAsync(string message) => ShowDialogAsync(new ContentDialog(DialogHost)
    {
        Title = "SSHTunnel",
        Content = CreateDialogText(message),
        CloseButtonText = "확인",
        DefaultButton = ContentDialogButton.Close,
    });

    public async Task<bool> EditTunnelAsync(TunnelEditorViewModel editor) =>
        await ShowDialogAsync(new TunnelEditorDialog(DialogHost, editor)) == ContentDialogResult.Primary;

    private async Task<ContentDialogResult> ShowDialogAsync(ContentDialog dialog)
    {
        await _dialogGate.WaitAsync();
        try
        {
            BringToFront(); // A hidden owner would leave the dialog invisible (§6.1).
            return await dialog.ShowAsync();
        }
        finally
        {
            _dialogGate.Release();
        }
    }

    private static TextBlock CreateDialogText(string text, bool monospace = false) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        MaxWidth = 560,
        FontFamily = monospace ? new System.Windows.Media.FontFamily("Cascadia Mono, Consolas, Malgun Gothic") : SystemFonts.MessageFontFamily,
    };

    /// <summary>
    /// Runs an async UI operation and blocks the calling thread for its result. Host key checks arrive on an SSH
    /// thread; if one ever arrives on the UI thread, a nested dispatcher frame keeps the UI responsive instead of deadlocking.
    /// </summary>
    private T RunOnUiAndWait<T>(Func<Task<T>> operation)
    {
        if (!Dispatcher.CheckAccess())
        {
            return Dispatcher.InvokeAsync(operation).Task.Unwrap().GetAwaiter().GetResult();
        }

        var task = operation();
        var frame = new DispatcherFrame();
        task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        return task.GetAwaiter().GetResult();
    }
}
