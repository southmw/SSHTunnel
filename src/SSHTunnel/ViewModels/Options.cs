using SSHTunnel.Models;
using SSHTunnel.Services;

namespace SSHTunnel.ViewModels;

public sealed record TunnelTypeOption(TunnelType Value, string Label);

public sealed record LaunchPreset(string Name, string Command, int? TargetPort);

public static class TunnelOptions
{
    public static IReadOnlyList<TunnelTypeOption> Types { get; } =
    [
        new(TunnelType.Local, "로컬 포워딩 (-L) : PC에서 서버의 서비스 접근"),
        new(TunnelType.Remote, "리버스 포워딩 (-R) : 서버에서 PC의 서비스 접근"),
        new(TunnelType.Dynamic, "SOCKS5 프록시 (-D) : 서버를 경유해 인터넷이나 내부망 접근"),
    ];

    public static IReadOnlyList<LaunchPreset> Presets { get; } =
    [
        new("웹 브라우저 (HTTP)", "http://localhost:{port}", 80),
        new("웹 브라우저 (HTTPS)", "https://localhost:{port}", 443),
        new("원격 데스크톱 (xrdp)", "mstsc /v:localhost:{port}", 3389),
        new("VNC 뷰어", "vncviewer localhost::{port}", 5900),
        new("SSH 터미널", "cmd /k ssh -p {port} {user}@localhost", 22),
        new("실행 안 함", "", null),
    ];

    /// <summary>Shown when the launch command matches no preset. Not applicable.</summary>
    public static LaunchPreset Custom { get; } = new("직접 입력", "", null);

    /// <summary>Presets offered in the tunnel editor: the real ones plus <see cref="Custom"/>.</summary>
    public static IReadOnlyList<LaunchPreset> EditorPresets { get; } = [.. Presets, Custom];

    /// <summary>The preset whose command is <paramref name="command"/>, or <see cref="Custom"/>.</summary>
    public static LaunchPreset Match(string? command)
    {
        var trimmed = command?.Trim() ?? "";
        return Presets.FirstOrDefault(p => string.Equals(p.Command, trimmed, StringComparison.OrdinalIgnoreCase)) ?? Custom;
    }
}

/// <summary>Header status, which also drives the tray icon colour.</summary>
public enum ConnectionStatusKind
{
    Idle,
    Connecting,
    Connected,
    Partial,
    Reconnecting,
}

public interface IDialogService
{
    /// <summary>Asks whether to trust a server host key. Called from an SSH thread; blocks until answered.</summary>
    bool ConfirmHostKey(HostKeyCheck check);

    Task<bool> ConfirmAsync(string title, string message, string confirmText);

    Task ShowErrorAsync(string message);

    /// <returns>true when the user pressed Save.</returns>
    Task<bool> EditTunnelAsync(TunnelEditorViewModel editor);
}
