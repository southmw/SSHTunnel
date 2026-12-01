namespace SSHTunnel.Models;

public enum ThemePreference
{
    System,
    Light,
    Dark,
}

/// <summary>App-wide settings persisted to settings.json (separate from profiles).</summary>
public sealed class AppSettings
{
    public ThemePreference Theme { get; set; } = ThemePreference.System;
}
