using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using SSHTunnel;
using SSHTunnel.Models;
using SSHTunnel.Services;
using SSHTunnel.ViewModels;
using SSHTunnel.Views;

/// <summary>
/// UI and ViewModel checks (docs/design.md §10.2, §10.3). Runs on an STA thread with a temporary data directory,
/// so the user's %APPDATA%\SSHTunnel is never touched. The window is rendered off-screen and never captured.
/// </summary>
public static class UiCheck
{
    private sealed class BindingErrorCollector : TraceListener
    {
        public List<string> Errors { get; } = new();

        public override void Write(string? message) { }

        public override void WriteLine(string? message)
        {
            if (message is not null)
            {
                Errors.Add(message);
            }
        }
    }

    private sealed class FakeDialogs : IDialogService
    {
        public bool EditResult { get; set; } = true;

        public Action<TunnelEditorViewModel>? OnEdit { get; set; }

        public bool ConfirmResult { get; set; } = true;

        public List<string> Errors { get; } = new();

        public bool ConfirmHostKey(HostKeyCheck check) => false;

        public Task<bool> ConfirmAsync(string title, string message, string confirmText) => Task.FromResult(ConfirmResult);

        public Task ShowErrorAsync(string message)
        {
            Errors.Add(message);
            return Task.CompletedTask;
        }

        public Task<bool> EditTunnelAsync(TunnelEditorViewModel editor)
        {
            OnEdit?.Invoke(editor);
            return Task.FromResult(EditResult);
        }
    }

    private static int _failures;

    private static void Check(bool ok, string name)
    {
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}");
        if (!ok)
        {
            _failures++;
        }
    }

    public static int Run()
    {
        var collector = new BindingErrorCollector();
        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Listeners.Add(collector);
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;

        var dataDir = Path.Combine(Path.GetTempPath(), "SSHTunnelTests-" + Guid.NewGuid().ToString("N"));
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                // A plain Application with the app's resources. Instantiating SSHTunnel.App would run its
                // OnStartup (single-instance mutex, real window, tray) once the dispatcher pumps.
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.Resources.MergedDictionaries.Add(new Wpf.Ui.Markup.ThemesDictionary { Theme = Wpf.Ui.Appearance.ApplicationTheme.Light });
                app.Resources.MergedDictionaries.Add(new Wpf.Ui.Markup.ControlsDictionary());
                foreach (var name in new[] { "AppResources", "Status.Light" })
                {
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri($"pack://application:,,,/SSHTunnel;component/Themes/{name}.xaml", UriKind.Absolute),
                    });
                }
                ViewModelChecks(Path.Combine(dataDir, "vm"));
                WindowChecks(Path.Combine(dataDir, "ui"));
                TrayChecks(Path.Combine(dataDir, "tray"));
                SingleInstanceCheck();
                ExeIconCheck();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        try
        {
            Directory.Delete(dataDir, recursive: true);
        }
        catch (IOException)
        {
        }

        if (failure is not null)
        {
            Console.WriteLine($"FAIL  unexpected exception: {failure}");
            return 1;
        }

        foreach (var e in collector.Errors)
        {
            Console.WriteLine($"BINDING  {e}");
        }

        Check(collector.Errors.Count == 0, $"no binding errors ({collector.Errors.Count})");
        Console.WriteLine(_failures == 0 ? "\nALL PASSED" : $"\n{_failures} FAILED");
        return _failures == 0 ? 0 : 1;
    }

    // ---------- ViewModel ----------
    private static void ViewModelChecks(string dir)
    {
        var dialogs = new FakeDialogs();
        var vm = new MainViewModel(dialogs, dir);
        var profile = vm.SelectedProfile!;

        Check(profile.Name == "내 서버" && profile.Host == "" && profile.Username == "" && profile.Subtitle == "호스트 미설정",
            $"generic defaults (name='{profile.Name}', subtitle='{profile.Subtitle}')");

        // Header button text per state (R9).
        var texts = new[] { SessionState.Disconnected, SessionState.Connecting, SessionState.Connected, SessionState.Reconnecting }
            .Select(s => { vm.State = s; return vm.ConnectButtonText; }).ToArray();
        vm.State = SessionState.Disconnected;
        Check(texts.SequenceEqual(["연결", "취소", "연결 해제", "연결 해제"]), $"header button text by state: {string.Join(",", texts)}");

        // Editor: cancel leaves the rule unchanged (R10).
        var rule = profile.Tunnels[0];
        dialogs.EditResult = false;
        dialogs.OnEdit = e => e.ListenPortText = "9999";
        RunSync(() => vm.EditTunnelCommand.ExecuteAsync(rule));
        Check(rule.ListenPort == 8080, "edit + cancel keeps original");

        // Editor: save applies.
        dialogs.EditResult = true;
        RunSync(() => vm.EditTunnelCommand.ExecuteAsync(rule));
        Check(rule.ListenPort == 9999, "edit + save applies");

        // Add + cancel adds nothing.
        dialogs.EditResult = false;
        dialogs.OnEdit = null;
        RunSync(() => vm.AddTunnelCommand.ExecuteAsync(null));
        Check(profile.Tunnels.Count == 1, "add + cancel adds nothing");

        // Add + save adds one.
        dialogs.EditResult = true;
        dialogs.OnEdit = e => { e.Type = TunnelType.Dynamic; e.ListenPortText = "1080"; };
        RunSync(() => vm.AddTunnelCommand.ExecuteAsync(null));
        Check(profile.Tunnels.Count == 2 && profile.Tunnels[1].Type == TunnelType.Dynamic, "add + save adds tunnel");

        // Editor validation.
        var editor = new TunnelEditorViewModel("t", new TunnelRule(), profile.Tunnels);
        editor.ListenPortText = "70000";
        var badPort = !editor.IsValid && editor.ListenPortError is not null;
        editor.ListenPortText = "1080";
        var duplicate = editor.ListenPortError?.Contains("이미") == true;
        editor.ListenPortText = "8081";
        editor.TargetHost = " ";
        var emptyHost = !editor.IsValid && editor.TargetHostError is not null;
        editor.Type = TunnelType.Dynamic;
        var dynamicIgnoresTarget = editor.IsValid && !editor.ShowTarget;
        editor.Type = TunnelType.Remote;
        var remoteHidesClient = !editor.ShowClient && editor.ShowRemoteNote;
        Check(badPort && duplicate && emptyHost && dynamicIgnoresTarget && remoteHidesClient,
            $"editor validation (port={badPort}, dup={duplicate}, host={emptyHost}, -D={dynamicIgnoresTarget}, -R={remoteHidesClient})");
        editor.Type = TunnelType.Local;
        Check(editor.Summary.Contains("(서버에서)"), $"editor live summary: {editor.Summary}");

        // The client preset box starts on the preset matching the command and follows edits to it.
        var fresh = new TunnelEditorViewModel("t", new TunnelRule(), []);
        var initial = fresh.SelectedPreset?.Name;
        var rdp = new TunnelEditorViewModel("t", new TunnelRule { LaunchCommand = "mstsc /v:localhost:{port}" }, []).SelectedPreset?.Name;
        var none = new TunnelEditorViewModel("t", new TunnelRule { LaunchCommand = "" }, []).SelectedPreset?.Name;
        fresh.LaunchCommand = "putty -P {port} localhost";
        var custom = fresh.SelectedPreset == TunnelOptions.Custom && !fresh.ApplyPresetCommand.CanExecute(null);
        fresh.SelectedPreset = TunnelOptions.Presets.First(p => p.Name == "VNC 뷰어");
        fresh.ApplyPresetCommand.Execute(null);
        var applied = fresh.LaunchCommand == "vncviewer localhost::{port}" && fresh.SelectedPreset.Name == "VNC 뷰어" && fresh.TargetPortText == "5900";
        Check(initial == "웹 브라우저 (HTTP)" && rdp == "원격 데스크톱 (xrdp)" && none == "실행 안 함" && custom && applied,
            $"editor client preset follows command (new={initial}, rdp={rdp}, empty={none}, custom={custom}, apply={applied})");

        // Delete with confirmation.
        dialogs.ConfirmResult = false;
        RunSync(() => vm.RemoveTunnelCommand.ExecuteAsync(profile.Tunnels[1]));
        var keptOnCancel = profile.Tunnels.Count == 2;
        dialogs.ConfirmResult = true;
        RunSync(() => vm.RemoveTunnelCommand.ExecuteAsync(profile.Tunnels[1]));
        Check(keptOnCancel && profile.Tunnels.Count == 1, "remove tunnel asks for confirmation");

        // Editing locked while connected (D7).
        vm.State = SessionState.Connected;
        var locked = !vm.EditTunnelCommand.CanExecute(rule) && !vm.AddTunnelCommand.CanExecute(null) && !vm.CanEditProfile;
        vm.State = SessionState.Disconnected;
        Check(locked, "editing locked while connected");

        // Log (R11).
        vm.IsLogExpanded = false;
        var before = vm.UnreadLogCount;
        vm.AppendLog("info line");
        var counted = vm.UnreadLogCount == before + 1 && vm.LastLogLine.EndsWith("info line");
        vm.AppendLog("boom", isError: true);
        Check(counted && vm.IsLogExpanded && vm.UnreadLogCount == 0, "log counts unread and auto-expands on error");

        // Auto-save (D14): text fields debounce, checkboxes immediate.
        var file = Path.Combine(dir, "profiles.json");
        profile.SavePassword = false;
        var immediate = File.ReadAllText(file).Contains("\"SavePassword\": false");
        profile.Host = "10.0.0.5";
        var notYet = !File.ReadAllText(file).Contains("10.0.0.5");
        Pump(TimeSpan.FromSeconds(1.5));
        var debounced = File.ReadAllText(file).Contains("10.0.0.5");
        Check(immediate && notYet && debounced, $"auto-save (immediate={immediate}, debounce-wait={notYet}, saved={debounced})");

        // Password never stored in plain text; omitted when SavePassword is off.
        profile.Password = "s3cret-pass";
        profile.SavePassword = true;
        var json = File.ReadAllText(file);
        Check(!json.Contains("s3cret-pass") && json.Contains("ProtectedPassword\": \""), "password stored encrypted only");

        // Theme persistence (R13).
        vm.SetThemeCommand.Execute(ThemePreference.Dark);
        var reloaded = new MainViewModel(new FakeDialogs(), dir);
        Check(reloaded.Theme == ThemePreference.Dark && reloaded.IsThemeDark && reloaded.SelectedProfile!.Host == "10.0.0.5",
            "theme and profile reload from disk");

        // Validation before connect.
        var p2 = reloaded.SelectedProfile!;
        p2.Password = "";
        RunSync(() => reloaded.ConnectCommand.ExecuteAsync(null));
        Check(reloaded.State == SessionState.Disconnected, "connect blocked by validation (no password)");
    }

    // ---------- Window ----------
    private static void WindowChecks(string dir)
    {
        var window = new MainWindow(dir)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -30000,
            Top = -30000,
            ShowActivated = false,
            ShowInTaskbar = false,
        };
        var vm = window.ViewModel;
        window.Show();
        Pump(TimeSpan.FromMilliseconds(300));

        foreach (var theme in new[] { ThemePreference.Light, ThemePreference.Dark, ThemePreference.System })
        {
            vm.Theme = theme;
            Pump(TimeSpan.FromMilliseconds(200));
            var brush = (System.Windows.Media.SolidColorBrush)Application.Current.Resources["StatusActiveBrush"];
            Console.WriteLine($"      theme {theme}: StatusActiveBrush={brush.Color}");
        }

        var darkBrush = ApplyAndRead(vm, ThemePreference.Dark);
        var lightBrush = ApplyAndRead(vm, ThemePreference.Light);
        Check(darkBrush != lightBrush, $"status colours swap with theme (light={lightBrush}, dark={darkBrush})");

        // Render each header state.
        foreach (var state in Enum.GetValues<SessionState>())
        {
            vm.State = state;
            Pump(TimeSpan.FromMilliseconds(50));
        }

        vm.State = SessionState.Disconnected;

        // Log expand/collapse resizes the row.
        Snapshot(window, "log-collapsed");
        vm.IsLogExpanded = true;
        Pump(TimeSpan.FromMilliseconds(600)); // expand animation
        Snapshot(window, "log-expanded");
        var expandedHeight = ((FrameworkElement)window.FindName("LogExpander")!).ActualHeight;
        CheckExpandedLayout(window, "default size");

        // [복사]/[지우기] sit in the expander header only while expanded; clicking one must not collapse the log.
        var actions = (FrameworkElement)window.FindName("LogActions")!;
        var clear = (System.Windows.Controls.Button)((System.Windows.Controls.Panel)actions).Children[1];
        var actionsShown = actions.IsVisible;
        var logLength = vm.LogText.Length;
        var pressHandled = MousePressIsHandled(clear);
        InvokeButton(clear);
        Pump(TimeSpan.FromMilliseconds(300));
        var cleared = logLength > 0 && vm.LogText.Length == 0;
        Check(actionsShown && pressHandled && cleared && vm.IsLogExpanded,
            $"log actions in expanded header (shown={actionsShown}, press handled by button={pressHandled}, cleared={cleared}, still expanded={vm.IsLogExpanded})");

        // Shortest allowed window: expanding raises MinHeight so both fit.
        window.Height = 400;
        Pump(TimeSpan.FromMilliseconds(300));
        Snapshot(window, "log-expanded-min");
        CheckExpandedLayout(window, $"min size {window.ActualHeight:0}");

        // Dragging the splitter far up (simulated: GridSplitter rewrites the star weights) must not eat the body.
        var logRow = (System.Windows.Controls.RowDefinition)window.FindName("LogRow")!;
        window.Height = 800;
        logRow.Height = new GridLength(5000, GridUnitType.Star);
        Pump(TimeSpan.FromMilliseconds(300));
        Snapshot(window, "log-expanded-dragged");
        CheckExpandedLayout(window, "splitter dragged up");
        vm.IsLogExpanded = false;
        Pump(TimeSpan.FromMilliseconds(600)); // collapse animation
        var collapsedHeight = ((FrameworkElement)window.FindName("LogExpander")!).ActualHeight;
        Check(expandedHeight > collapsedHeight + 100 && !actions.IsVisible,
            $"log expands and collapses ({collapsedHeight:0} → {expandedHeight:0} px, header actions hidden when collapsed={!actions.IsVisible})");

        // Tunnel editor dialog renders (then closed without saving).
        var host = (Wpf.Ui.Controls.ContentDialogHost)window.FindName("DialogHost")!;
        var dialog = new TunnelEditorDialog(host, new TunnelEditorViewModel("터널 편집", vm.SelectedProfile!.Tunnels[0], []));
        var pending = dialog.ShowAsync();
        Pump(TimeSpan.FromMilliseconds(300));
        var rendered = dialog.IsLoaded && dialog.ActualWidth > 0;
        dialog.Hide();
        Pump(TimeSpan.FromMilliseconds(200));
        Check(rendered && pending.IsCompleted, $"tunnel editor dialog renders and closes ({dialog.ActualWidth:0} px)");

        // Close button hides to tray instead of exiting (R5).
        var hidden = false;
        window.HiddenToTray += () => hidden = true;
        window.Close();
        Pump(TimeSpan.FromMilliseconds(100));
        Check(hidden && !window.IsVisible, "close hides window to tray");

        window.PrepareForExit();
        window.Close();
    }

    /// <summary>
    /// With the log expanded, the tunnel list keeps its column header and a row, and the log box fills the expander
    /// (it used to be squeezed into one centred line while the tunnel list was clipped).
    /// </summary>
    private static void CheckExpandedLayout(Window window, string label)
    {
        var grid = (FrameworkElement)window.FindName("TunnelGrid")!;
        var expander = (FrameworkElement)window.FindName("LogExpander")!;
        var logBox = (FrameworkElement)window.FindName("LogBox")!;
        var logBottom = logBox.TranslatePoint(new Point(0, logBox.ActualHeight), expander).Y;
        var expanderBottom = expander.TranslatePoint(new Point(0, expander.ActualHeight), (UIElement)window.Content).Y;
        var contentHeight = ((FrameworkElement)window.Content).ActualHeight;
        var gap = expander.ActualHeight - logBottom;
        var ok = grid.ActualHeight >= 80 && logBox.ActualHeight >= 60 && gap <= 24 && expanderBottom <= contentHeight + 0.5;
        Check(ok, $"expanded log layout, {label} (tunnel list {grid.ActualHeight:0} px, log box {logBox.ActualHeight:0} px, " +
                  $"gap below log {gap:0} px, log bottom {expanderBottom:0}/{contentHeight:0})");
    }

    private static System.Windows.Media.Color ApplyAndRead(MainViewModel vm, ThemePreference theme)
    {
        vm.Theme = theme;
        Pump(TimeSpan.FromMilliseconds(200));
        return ((System.Windows.Media.SolidColorBrush)Application.Current.Resources["StatusActiveBrush"]).Color;
    }

    // ---------- Tray ----------
    private static void TrayChecks(string dir)
    {
        var vm = new MainViewModel(new FakeDialogs(), dir);
        var shown = 0;
        using var tray = new TrayIconService(vm, () => shown++, () => { }, () => false);
        foreach (var state in Enum.GetValues<SessionState>())
        {
            vm.State = state; // Creates and caches a status icon for each state.
        }

        vm.State = SessionState.Disconnected;
        // Balloon notifications are left to the manual checklist so tests never pop toasts on the desktop.
        Check(shown == 0, "tray icon created for every status without opening the window");
    }

    // ---------- Single instance (D10) ----------
    private static void SingleInstanceCheck()
    {
        var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value;
        var exists = Mutex.TryOpenExisting($@"Local\SSHTunnel.SingleInstance.{sid}", out var existing);
        existing?.Dispose();
        Console.WriteLine($"      info: real app's single-instance mutex is {(exists ? "held (SSHTunnel is running)" : "free")}");
        var scope = ".test-" + Guid.NewGuid().ToString("N");
        using var activated = new ManualResetEventSlim();
        using var first = SingleInstance.TryAcquire(activated.Set, scope);
        var second = SingleInstance.TryAcquire(() => { }, scope);
        var signalled = activated.Wait(TimeSpan.FromSeconds(3));
        Check(first is not null && second is null && signalled, $"second instance is refused and activates the first (first={first is not null}, second={second is not null}, signalled={signalled})");
    }

    // ---------- Icon resource (§6.2) ----------
    private static void ExeIconCheck()
    {
        var exe = Path.Combine(AppContext.BaseDirectory, "SSHTunnel.exe");
        if (!File.Exists(exe))
        {
            Check(false, $"SSHTunnel.exe not found next to tests: {exe}");
            return;
        }

        // The icon's rounded-square background is dark navy (#1E3A5F); the generic exe icon is not.
        using var icon = System.Drawing.Icon.ExtractAssociatedIcon(exe)!;
        using var bitmap = icon.ToBitmap();
        // Sample the background just below the tunnel; downscaling darkens it slightly, hence the tolerance.
        var pixel = bitmap.GetPixel(bitmap.Width / 2, (int)(bitmap.Height * 0.92));
        var navy = Math.Abs(pixel.R - 0x1E) < 24 && Math.Abs(pixel.G - 0x3A) < 24 && Math.Abs(pixel.B - 0x5F) < 24;
        Check(navy, $"exe carries the app icon (sampled #{pixel.R:X2}{pixel.G:X2}{pixel.B:X2})");
    }

    // ---------- Dispatcher helpers ----------
    private static void RunSync(Func<Task> action)
    {
        var task = action();
        var frame = new DispatcherFrame();
        task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        Dispatcher.PushFrame(frame);
        task.GetAwaiter().GetResult();
    }

    /// <summary>
    /// Raises a left mouse press on <paramref name="element"/> and reports whether it came back handled. The expander's
    /// header toggle reacts only to unhandled presses, so a handled press means clicking the element cannot toggle it.
    /// (A synthetic press cannot produce a full Click: ButtonBase needs real mouse capture and hover.)
    /// </summary>
    private static bool MousePressIsHandled(UIElement element)
    {
        var press = new System.Windows.Input.MouseButtonEventArgs(
            System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, System.Windows.Input.MouseButton.Left)
        {
            RoutedEvent = UIElement.MouseLeftButtonDownEvent,
        };
        element.RaiseEvent(press);
        element.ReleaseMouseCapture();
        return press.Handled;
    }

    private static void InvokeButton(System.Windows.Controls.Button button) =>
        ((System.Windows.Automation.Provider.IInvokeProvider)new System.Windows.Automation.Peers.ButtonAutomationPeer(button)
            .GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)!).Invoke();

    /// <summary>Saves a PNG of the window when SSHTUNNEL_SNAPSHOT_DIR is set (for eyeballing layout; never by default).</summary>
    private static void Snapshot(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("SSHTUNNEL_SNAPSHOT_DIR") is not { Length: > 0 } dir)
        {
            return;
        }

        Directory.CreateDirectory(dir);
        var content = (FrameworkElement)window.Content;
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)content.ActualWidth, (int)content.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        var background = new System.Windows.Media.DrawingVisual();
        using (var dc = background.RenderOpen())
        {
            dc.DrawRectangle((System.Windows.Media.Brush)Application.Current.Resources["ApplicationBackgroundBrush"], null,
                new Rect(0, 0, content.ActualWidth, content.ActualHeight));
        }

        bitmap.Render(background);
        bitmap.Render(content);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(dir, name + ".png"));
        encoder.Save(file);
    }

    private static void Pump(TimeSpan duration)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = duration };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }
}
