using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using SSHTunnel.Models;

namespace SSHTunnel.Services;

/// <summary>Persists profiles to profiles.json in the data directory (default %APPDATA%\SSHTunnel).</summary>
public sealed class ProfileStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public ProfileStore(string? dataDirectory = null)
    {
        var dir = dataDirectory ?? AppPaths.DefaultDataDirectory;
        Directory.CreateDirectory(dir);
        FilePath = Path.Combine(dir, "profiles.json");
    }

    public string FilePath { get; }

    public List<ServerProfile> Load()
    {
        if (!File.Exists(FilePath))
        {
            return new List<ServerProfile>();
        }

        List<ServerProfile> profiles;
        try
        {
            profiles = JsonSerializer.Deserialize<List<ServerProfile>>(File.ReadAllText(FilePath), JsonOptions) ?? new();
        }
        catch (JsonException)
        {
            // Keep the broken file for manual recovery instead of overwriting it silently.
            File.Copy(FilePath, FilePath + $".broken-{DateTime.Now:yyyyMMddHHmmss}", overwrite: true);
            return new List<ServerProfile>();
        }

        foreach (var profile in profiles)
        {
            if (!string.IsNullOrEmpty(profile.ProtectedPassword))
            {
                profile.Password = CredentialProtector.Unprotect(profile.ProtectedPassword);
            }
        }

        return profiles;
    }

    public void Save(IEnumerable<ServerProfile> profiles)
    {
        var list = profiles.ToList();
        foreach (var profile in list)
        {
            profile.ProtectedPassword = profile.SavePassword && profile.Password.Length > 0
                ? CredentialProtector.Protect(profile.Password)
                : null;
        }

        AppPaths.WriteAllTextAtomic(FilePath, JsonSerializer.Serialize(list, JsonOptions));
    }
}
