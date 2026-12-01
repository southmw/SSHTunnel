using System.Windows;
using System.Windows.Threading;
using SSHTunnel.Services;

namespace SSHTunnel;

public partial class App : Application
{
    private SingleInstance? _instance;
    private MainWindow? _window;
    private TrayIconService? _tray;
    private bool _exiting;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _instance = SingleInstance.TryAcquire(() => Dispatcher.BeginInvoke(ShowMainWindow));
        if (_instance is null)
        {
            Shutdown(); // The running instance was asked to show its window (D10).
            return;
        }

        _window = new MainWindow();
        MainWindow = _window;
        _tray = new TrayIconService(_window.ViewModel, ShowMainWindow, ExitApplication, () => _window.IsVisible);
        _window.HiddenToTray += _tray.ShowHiddenHint;
        _window.Show();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);
        ExitApplication(); // Windows logoff/shutdown follows the same path as tray [Exit] (§5.4).
    }

    private void ShowMainWindow() => _window?.BringToFront();

    private void ExitApplication()
    {
        if (_exiting)
        {
            return;
        }

        _exiting = true;
        _window?.ViewModel.Shutdown();
        _tray?.Dispose();
        _window?.PrepareForExit();
        _window?.Close();
        _instance?.Dispose();
        Shutdown();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        System.Windows.MessageBox.Show(e.Exception.Message, "SSHTunnel 오류", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
