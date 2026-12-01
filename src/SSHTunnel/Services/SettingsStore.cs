using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using SSHTunnel.Models;

namespace SSHTunnel.Services;

/// <summary>Persists <see cref="AppSettings"/> to settings.json in the data directory.</summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public SettingsStore(string? dataDirectory = null)
    {
        var dir = dataDirectory ?? AppPaths.DefaultDataDirectory;
        Directory.CreateDirectory(dir);
        FilePath = Path.Combine(dir, "settings.json");
    }

    public string FilePath { get; }

    public AppSettings Load()
    {
        try
        {
            return File.Exists(FilePath)
                ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), JsonOptions) ?? new AppSettings()
                : new AppSettings();
        }
        catch (JsonException)
        {
            return new AppSettings(); // Only cosmetic settings live here; fall back to defaults.
        }
    }

    public void Save(AppSettings settings) =>
        AppPaths.WriteAllTextAtomic(FilePath, JsonSerializer.Serialize(settings, JsonOptions));
}
