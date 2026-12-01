using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using SSHTunnel.Models;

namespace SSHTunnel.Services;

/// <summary>Opens a local client (browser, RDP, VNC, terminal...) pointed at a tunnel.</summary>
public static class ClientLauncher
{
    public static string Expand(TunnelRule rule, ServerProfile profile) =>
        rule.LaunchCommand
            .Replace("{port}", rule.ListenPort.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
            .Replace("{user}", profile.Username, StringComparison.OrdinalIgnoreCase)
            .Replace("{host}", "localhost", StringComparison.OrdinalIgnoreCase)
            .Trim();

    /// <returns>The command that was executed.</returns>
    public static string Launch(TunnelRule rule, ServerProfile profile)
    {
        var command = Expand(rule, profile);
        if (command.Length == 0)
        {
            throw new InvalidOperationException("실행 명령이 비어 있습니다. 터널 설정에서 클라이언트 실행 명령을 입력하세요.");
        }

        ProcessStartInfo psi;
        if (Uri.TryCreate(command, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            psi = new ProcessStartInfo(command) { UseShellExecute = true };
        }
        else
        {
            var (file, args) = Split(command);
            psi = new ProcessStartInfo(file, args) { UseShellExecute = true };
        }

        try
        {
            Process.Start(psi);
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException($"실행할 수 없습니다: {psi.FileName}\n{ex.Message}", ex);
        }

        return command;
    }

    private static (string File, string Args) Split(string command)
    {
        if (command.StartsWith('"'))
        {
            var end = command.IndexOf('"', 1);
            if (end > 0)
            {
                return (command[1..end], command[(end + 1)..].Trim());
            }
        }

        var space = command.IndexOf(' ');
        return space < 0 ? (command, string.Empty) : (command[..space], command[(space + 1)..].Trim());
    }
}
