using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SSHTunnel.Models;

namespace SSHTunnel.ViewModels;

/// <summary>
/// Edits a working copy of a tunnel. Nothing reaches the original rule until <see cref="ApplyTo"/> is called,
/// so Cancel simply discards this object.
/// </summary>
public partial class TunnelEditorViewModel : ObservableObject
{
    private static readonly HashSet<string> InputProperties =
    [
        nameof(Type), nameof(ListenPortText), nameof(TargetHost), nameof(TargetPortText), nameof(BindAll),
    ];

    private readonly IReadOnlyList<TunnelRule> _otherRules;

    public TunnelEditorViewModel(string title, TunnelRule source, IEnumerable<TunnelRule> otherRules)
    {
        Title = title;
        _otherRules = otherRules.ToList();
        _enabled = source.Enabled;
        _type = source.Type;
        _listenPortText = source.ListenPort.ToString(CultureInfo.InvariantCulture);
        _targetHost = source.TargetHost;
        _targetPortText = source.TargetPort.ToString(CultureInfo.InvariantCulture);
        _bindAll = source.BindAll;
        _launchCommand = source.LaunchCommand;
        _autoLaunch = source.AutoLaunch;
        _selectedPreset = TunnelOptions.Match(_launchCommand);
    }

    public string Title { get; }

    public IReadOnlyList<TunnelTypeOption> TunnelTypes => TunnelOptions.Types;

    public IReadOnlyList<LaunchPreset> Presets => TunnelOptions.EditorPresets;

    private bool _enabled;

    [ObservableProperty]
    private TunnelType _type;

    [ObservableProperty]
    private string _listenPortText;

    [ObservableProperty]
    private string _targetHost;

    [ObservableProperty]
    private string _targetPortText;

    [ObservableProperty]
    private bool _bindAll;

    [ObservableProperty]
    private string _launchCommand;

    [ObservableProperty]
    private bool _autoLaunch;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyPresetCommand))]
    private LaunchPreset? _selectedPreset;

    public bool ShowTarget => Type != TunnelType.Dynamic;

    /// <summary>A reverse tunnel listens on the server, so there is nothing to open on the PC.</summary>
    public bool ShowClient => Type != TunnelType.Remote;

    public bool ShowRemoteNote => Type == TunnelType.Remote;

    public string? ListenPortError
    {
        get
        {
            if (ParsePort(ListenPortText) is not { } port)
            {
                return "1~65535 사이의 숫자를 입력하세요.";
            }

            var onServer = Type == TunnelType.Remote;
            var taken = _otherRules.Any(r => r.Enabled && (r.Type == TunnelType.Remote) == onServer && r.ListenPort == port);
            return taken ? $"{(onServer ? "서버" : "PC")}에서 다른 터널이 이미 쓰는 포트입니다." : null;
        }
    }

    public string? TargetHostError => ShowTarget && string.IsNullOrWhiteSpace(TargetHost) ? "대상 호스트를 입력하세요." : null;

    public string? TargetPortError => ShowTarget && ParsePort(TargetPortText) is null ? "1~65535 사이의 숫자를 입력하세요." : null;

    public bool IsValid => ListenPortError is null && TargetHostError is null && TargetPortError is null;

    /// <summary>Live route preview, e.g. "PC 127.0.0.1:8080 → (서버에서) localhost:80".</summary>
    public string Summary => BuildRule().Summary;

    [RelayCommand(CanExecute = nameof(CanApplyPreset))]
    private void ApplyPreset()
    {
        if (SelectedPreset is not { } preset)
        {
            return;
        }

        LaunchCommand = preset.Command;
        if (preset.TargetPort is { } port && Type == TunnelType.Local)
        {
            TargetPortText = port.ToString(CultureInfo.InvariantCulture);
        }
    }

    private bool CanApplyPreset() => SelectedPreset is not null && SelectedPreset != TunnelOptions.Custom;

    /// <summary>Keeps the preset box in step with the command, so it never shows a preset the command no longer matches.</summary>
    partial void OnLaunchCommandChanged(string value)
    {
        var match = TunnelOptions.Match(value);
        if (SelectedPreset != match)
        {
            SelectedPreset = match;
        }
    }

    /// <summary>Copies the edited values into <paramref name="target"/>. Only call when <see cref="IsValid"/>.</summary>
    public void ApplyTo(TunnelRule target)
    {
        if (!IsValid)
        {
            throw new InvalidOperationException("Invalid tunnel settings.");
        }

        target.CopySettingsFrom(BuildRule());
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is { } name && InputProperties.Contains(name))
        {
            foreach (var derived in new[]
                     {
                         nameof(ShowTarget), nameof(ShowClient), nameof(ShowRemoteNote), nameof(ListenPortError),
                         nameof(TargetHostError), nameof(TargetPortError), nameof(IsValid), nameof(Summary),
                     })
            {
                base.OnPropertyChanged(new PropertyChangedEventArgs(derived));
            }
        }
    }

    private TunnelRule BuildRule() => new()
    {
        Enabled = _enabled,
        Type = Type,
        ListenPort = ParsePort(ListenPortText) ?? 0,
        TargetHost = TargetHost.Trim(),
        TargetPort = ParsePort(TargetPortText) ?? 0,
        BindAll = BindAll,
        LaunchCommand = LaunchCommand,
        AutoLaunch = AutoLaunch,
    };

    private static int? ParsePort(string text) =>
        int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is >= 1 and <= 65535
            ? port
            : null;
}
