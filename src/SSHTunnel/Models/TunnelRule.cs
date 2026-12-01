using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace SSHTunnel.Models;

/// <summary>SSH port-forwarding direction.</summary>
public enum TunnelType
{
    /// <summary>-L : listen on the PC, forward to a host reachable from the server.</summary>
    Local,

    /// <summary>-R : listen on the server, forward to a host reachable from the PC.</summary>
    Remote,

    /// <summary>-D : SOCKS5 proxy on the PC, traffic exits from the server.</summary>
    Dynamic,
}

public enum TunnelStatus
{
    Idle,
    Active,
    Reconnecting,
    Error,
}

public partial class TunnelRule : ObservableObject
{
    [ObservableProperty]
    private bool _enabled = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary), nameof(TypeShort))]
    private TunnelType _type = TunnelType.Local;

    /// <summary>Port that listens: on the PC for Local/Dynamic, on the server for Remote.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    private int _listenPort = 8080;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    private string _targetHost = "localhost";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    private int _targetPort = 80;

    /// <summary>Bind to 0.0.0.0 instead of 127.0.0.1 so other machines can use the listening port.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    private bool _bindAll;

    /// <summary>Client to open on the PC. Placeholders: {port}, {user}, {host}.</summary>
    [ObservableProperty]
    private string _launchCommand = "http://localhost:{port}";

    [ObservableProperty]
    private bool _autoLaunch;

    [ObservableProperty]
    [property: JsonIgnore]
    [NotifyPropertyChangedFor(nameof(IsActive))]
    private TunnelStatus _status = TunnelStatus.Idle;

    [ObservableProperty]
    [property: JsonIgnore]
    private string _statusText = "대기";

    [JsonIgnore]
    public bool IsActive => Status == TunnelStatus.Active;

    [JsonIgnore]
    public string TypeShort => Type switch
    {
        TunnelType.Local => "-L",
        TunnelType.Remote => "-R",
        _ => "-D",
    };

    [JsonIgnore]
    public string BindAddress => BindAll ? "0.0.0.0" : "127.0.0.1";

    [JsonIgnore]
    public string Summary => Type switch
    {
        TunnelType.Local => $"PC {BindAddress}:{ListenPort}  →  (서버에서) {TargetHost}:{TargetPort}",
        TunnelType.Remote => $"서버 {BindAddress}:{ListenPort}  →  (PC에서) {TargetHost}:{TargetPort}",
        _ => $"PC {BindAddress}:{ListenPort}  SOCKS5 프록시 (서버 경유)",
    };

    /// <summary>Copy of the persisted settings (runtime status is not copied).</summary>
    public TunnelRule Clone()
    {
        var copy = new TunnelRule();
        copy.CopySettingsFrom(this);
        return copy;
    }

    public void CopySettingsFrom(TunnelRule other)
    {
        Enabled = other.Enabled;
        Type = other.Type;
        ListenPort = other.ListenPort;
        TargetHost = other.TargetHost;
        TargetPort = other.TargetPort;
        BindAll = other.BindAll;
        LaunchCommand = other.LaunchCommand;
        AutoLaunch = other.AutoLaunch;
    }

    public void SetStatus(TunnelStatus status, string? detail = null)
    {
        Status = status;
        var text = status switch
        {
            TunnelStatus.Active => "활성",
            TunnelStatus.Reconnecting => "재연결 중",
            TunnelStatus.Error => "오류",
            _ => "대기",
        };
        StatusText = detail is null ? text : $"{text}: {detail}";
    }
}
