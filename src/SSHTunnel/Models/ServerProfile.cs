using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace SSHTunnel.Models;

public partial class ServerProfile : ObservableObject
{
    [ObservableProperty]
    private string _name = "내 서버";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Subtitle))]
    private string _host = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Subtitle))]
    private int _sshPort = 22;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Subtitle))]
    private string _username = string.Empty;

    [ObservableProperty]
    private bool _savePassword = true;

    [ObservableProperty]
    private bool _autoReconnect = true;

    /// <summary>Plain password, memory only. Observable so edits trigger auto-save.</summary>
    [ObservableProperty]
    [property: JsonIgnore]
    private string _password = string.Empty;

    /// <summary>Password encrypted with Windows DPAPI (current user). Persisted.</summary>
    public string? ProtectedPassword { get; set; }

    /// <summary>SHA256 fingerprint of the server host key accepted by the user (trust on first use).</summary>
    public string? TrustedHostKey { get; set; }

    public ObservableCollection<TunnelRule> Tunnels { get; set; } = new();

    /// <summary>Second line in the profile list.</summary>
    [JsonIgnore]
    public string Subtitle => string.IsNullOrWhiteSpace(Host)
        ? "호스트 미설정"
        : string.IsNullOrWhiteSpace(Username) ? $"{Host}:{SshPort}" : $"{Username}@{Host}:{SshPort}";
}
