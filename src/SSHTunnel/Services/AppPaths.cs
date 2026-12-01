using System.IO;

namespace SSHTunnel.Services;

public static class AppPaths
{
    /// <summary>%APPDATA%\SSHTunnel</summary>
    public static string DefaultDataDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SSHTunnel");

    /// <summary>Writes text via a temp file so a crash never leaves a half-written file.</summary>
    public static void WriteAllTextAtomic(string path, string contents)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, contents);
        File.Move(tmp, path, overwrite: true);
    }
}
