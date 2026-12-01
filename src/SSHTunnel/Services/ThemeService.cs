using System.Windows;
using SSHTunnel.Models;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace SSHTunnel.Services;

/// <summary>Applies light/dark/system theme at runtime without restart (docs/design.md §6.3).</summary>
public sealed class ThemeService
{
    private const WindowBackdropType Backdrop = WindowBackdropType.Mica;
    private Window? _watchedWindow;

    public ThemeService()
    {
        // Fires for our own Apply calls and for Windows theme changes picked up by SystemThemeWatcher.
        ApplicationThemeManager.Changed += (theme, _) => ApplyStatusColors(theme);
    }

    public void Apply(ThemePreference preference, Window window)
    {
        if (_watchedWindow is not null)
        {
            SystemThemeWatcher.UnWatch(_watchedWindow);
            _watchedWindow = null;
        }

        var theme = preference switch
        {
            ThemePreference.Light => ApplicationTheme.Light,
            ThemePreference.Dark => ApplicationTheme.Dark,
            _ => IsSystemDark() ? ApplicationTheme.Dark : ApplicationTheme.Light,
        };
        ApplicationThemeManager.Apply(theme, Backdrop, updateAccent: true);
        ApplyStatusColors(theme);

        if (preference == ThemePreference.System)
        {
            SystemThemeWatcher.Watch(window, Backdrop, updateAccents: true);
            _watchedWindow = window;
        }
    }

    private static bool IsSystemDark() =>
        ApplicationThemeManager.GetSystemTheme() is SystemTheme.Dark or SystemTheme.Glow or SystemTheme.CapturedMotion or SystemTheme.HCBlack;

    private static void ApplyStatusColors(ApplicationTheme theme)
    {
        if (Application.Current is not { } app)
        {
            return;
        }

        var name = theme == ApplicationTheme.Dark ? "Dark" : "Light";
        var merged = app.Resources.MergedDictionaries;
        var existing = merged.FirstOrDefault(d => d.Source?.OriginalString.Contains("Themes/Status.") == true);
        if (existing?.Source?.OriginalString.EndsWith($"Status.{name}.xaml", StringComparison.Ordinal) == true)
        {
            return;
        }

        var replacement = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/SSHTunnel;component/Themes/Status.{name}.xaml", UriKind.Absolute),
        };
        if (existing is null)
        {
            merged.Add(replacement);
        }
        else
        {
            merged[merged.IndexOf(existing)] = replacement;
        }
    }
}
