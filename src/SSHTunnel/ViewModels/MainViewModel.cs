using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SSHTunnel.Models;
using SSHTunnel.Services;

namespace SSHTunnel.ViewModels;

public partial class MainViewModel : ObservableObject
{
    private const int MaxLogLength = 100_000;

    /// <summary>Text fields are saved after the user stops typing for this long (D14).</summary>
    private static readonly TimeSpan AutoSaveDelay = TimeSpan.FromSeconds(1);

    private static readonly HashSet<string> DebouncedProfileProperties =
    [
        nameof(ServerProfile.Name), nameof(ServerProfile.Host), nameof(ServerProfile.SshPort),
        nameof(ServerProfile.Username), nameof(ServerProfile.Password),
    ];

    private static readonly HashSet<string> ImmediateProfileProperties =
    [
        nameof(ServerProfile.SavePassword), nameof(ServerProfile.AutoReconnect),
    ];

    private readonly ProfileStore _profileStore;
    private readonly SettingsStore _settingsStore;
    private readonly AppSettings _settings;
    private readonly IDialogService _dialogs;
    private readonly StringBuilder _log = new();
    private readonly DispatcherTimer _autoSaveTimer;
    private TunnelSession? _session;
    private string? _lastSessionError;

    public MainViewModel(IDialogService dialogs, string? dataDirectory = null)
    {
        _dialogs = dialogs;
        _profileStore = new ProfileStore(dataDirectory);
        _settingsStore = new SettingsStore(dataDirectory);
        _settings = _settingsStore.Load();
        _theme = _settings.Theme;
        DataDirectory = Path.GetDirectoryName(_profileStore.FilePath)!;

        _autoSaveTimer = new DispatcherTimer { Interval = AutoSaveDelay };
        _autoSaveTimer.Tick += (_, _) => SaveProfiles();

        var loaded = _profileStore.Load();
        if (loaded.Count == 0)
        {
            loaded.Add(CreateDefaultProfile("내 서버"));
        }

        Profiles = new ObservableCollection<ServerProfile>(loaded);
        foreach (var profile in Profiles)
        {
            Track(profile);
        }

        Profiles.CollectionChanged += OnProfilesChanged;
        SelectedProfile = Profiles[0];
        AppendLog($"설정 폴더: {DataDirectory}");
    }

    /// <summary>Raised for events worth a tray notification while the window is hidden (§6.1).</summary>
    public event Action<string>? Notification;

    public ObservableCollection<ServerProfile> Profiles { get; }

    public string DataDirectory { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditProfile))]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand), nameof(ToggleConnectionCommand), nameof(RemoveProfileCommand), nameof(AddTunnelCommand))]
    private ServerProfile? _selectedProfile;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle), nameof(IsConnecting), nameof(ShowStatusDot), nameof(CanEditProfile), nameof(StatusKind), nameof(StatusText), nameof(ConnectButtonText))]
    [NotifyCanExecuteChangedFor(
        nameof(ConnectCommand), nameof(DisconnectCommand), nameof(ToggleConnectionCommand), nameof(AddProfileCommand),
        nameof(RemoveProfileCommand), nameof(AddTunnelCommand), nameof(EditTunnelCommand), nameof(DuplicateTunnelCommand),
        nameof(RemoveTunnelCommand))]
    private SessionState _state = SessionState.Disconnected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsThemeSystem), nameof(IsThemeLight), nameof(IsThemeDark))]
    private ThemePreference _theme;

    [ObservableProperty]
    private string _logText = string.Empty;

    [ObservableProperty]
    private string _lastLogLine = string.Empty;

    [ObservableProperty]
    private int _unreadLogCount;

    [ObservableProperty]
    private bool _isLogExpanded;

    public bool IsIdle => State == SessionState.Disconnected;

    public bool IsConnecting => State == SessionState.Connecting;

    /// <summary>The status dot is replaced by a spinner while connecting.</summary>
    public bool ShowStatusDot => !IsConnecting;

    /// <summary>Editing is locked while a session exists (D7).</summary>
    public bool CanEditProfile => IsIdle && SelectedProfile is not null;

    public bool IsThemeSystem => Theme == ThemePreference.System;

    public bool IsThemeLight => Theme == ThemePreference.Light;

    public bool IsThemeDark => Theme == ThemePreference.Dark;

    // ---------- Header (R9) ----------
    private IEnumerable<TunnelRule> EnabledTunnels => SelectedProfile?.Tunnels.Where(t => t.Enabled) ?? [];

    public ConnectionStatusKind StatusKind => State switch
    {
        SessionState.Connecting => ConnectionStatusKind.Connecting,
        SessionState.Reconnecting => ConnectionStatusKind.Reconnecting,
        SessionState.Connected when EnabledTunnels.Any(t => !t.IsActive) => ConnectionStatusKind.Partial,
        SessionState.Connected => ConnectionStatusKind.Connected,
        _ => ConnectionStatusKind.Idle,
    };

    public string StatusText => State switch
    {
        SessionState.Connecting => "연결 중...",
        SessionState.Reconnecting => "재연결 중...",
        SessionState.Connected => $"연결됨 · 터널 {EnabledTunnels.Count(t => t.IsActive)}/{EnabledTunnels.Count()}",
        _ => "연결 안 됨",
    };

    /// <summary>Tooltip listing failed tunnels, or null when there are none.</summary>
    public string? FailedTunnelsText
    {
        get
        {
            var failed = EnabledTunnels.Where(t => t.Status == TunnelStatus.Error).ToList();
            return failed.Count == 0 ? null : string.Join(Environment.NewLine, failed.Select(t => $"{t.Summary}  ({t.StatusText})"));
        }
    }

    public string ConnectButtonText => State switch
    {
        SessionState.Disconnected => "연결",
        SessionState.Connecting => "취소",
        _ => "연결 해제",
    };

    // ---------- Profiles ----------
    [RelayCommand(CanExecute = nameof(IsIdle))]
    private void AddProfile()
    {
        var profile = CreateDefaultProfile($"새 서버 {Profiles.Count + 1}");
        Profiles.Add(profile);
        SelectedProfile = profile;
    }

    private bool CanRemoveProfile() => CanEditProfile;

    [RelayCommand(CanExecute = nameof(CanRemoveProfile))]
    private async Task RemoveProfileAsync()
    {
        if (SelectedProfile is not { } profile ||
            !await _dialogs.ConfirmAsync("프로필 삭제", $"'{profile.Name}' 프로필을 삭제할까요?", "삭제"))
        {
            return;
        }

        var index = Profiles.IndexOf(profile);
        Profiles.Remove(profile);
        if (Profiles.Count == 0)
        {
            Profiles.Add(CreateDefaultProfile("내 서버"));
        }

        SelectedProfile = Profiles[Math.Clamp(index, 0, Profiles.Count - 1)];
    }

    // ---------- Tunnels (R10) ----------
    private bool CanEditTunnels() => CanEditProfile;

    private bool CanEditTunnel(TunnelRule? rule) => IsIdle && rule is not null;

    [RelayCommand(CanExecute = nameof(CanEditTunnels))]
    private async Task AddTunnelAsync()
    {
        if (SelectedProfile is not { } profile)
        {
            return;
        }

        var rule = new TunnelRule { ListenPort = NextFreeListenPort(profile, 8080) };
        var editor = new TunnelEditorViewModel("터널 추가", rule, profile.Tunnels);
        if (await _dialogs.EditTunnelAsync(editor))
        {
            editor.ApplyTo(rule);
            profile.Tunnels.Add(rule);
        }
    }

    [RelayCommand(CanExecute = nameof(CanEditTunnel))]
    private async Task EditTunnelAsync(TunnelRule? rule)
    {
        if (rule is null || SelectedProfile is not { } profile)
        {
            return;
        }

        var editor = new TunnelEditorViewModel("터널 편집", rule, profile.Tunnels.Where(t => !ReferenceEquals(t, rule)));
        if (await _dialogs.EditTunnelAsync(editor))
        {
            editor.ApplyTo(rule);
            SaveProfiles();
        }
    }

    [RelayCommand(CanExecute = nameof(CanEditTunnel))]
    private async Task DuplicateTunnelAsync(TunnelRule? rule)
    {
        if (rule is null || SelectedProfile is not { } profile)
        {
            return;
        }

        var copy = rule.Clone();
        copy.ListenPort = NextFreeListenPort(profile, rule.ListenPort);
        var editor = new TunnelEditorViewModel("터널 복제", copy, profile.Tunnels);
        if (await _dialogs.EditTunnelAsync(editor))
        {
            editor.ApplyTo(copy);
            profile.Tunnels.Insert(profile.Tunnels.IndexOf(rule) + 1, copy);
        }
    }

    [RelayCommand(CanExecute = nameof(CanEditTunnel))]
    private async Task RemoveTunnelAsync(TunnelRule? rule)
    {
        if (rule is null || SelectedProfile is not { } profile)
        {
            return;
        }

        if (await _dialogs.ConfirmAsync("터널 삭제", $"이 터널을 삭제할까요?\n\n{rule.Summary}", "삭제"))
        {
            profile.Tunnels.Remove(rule);
        }
    }

    [RelayCommand]
    private void LaunchClient(TunnelRule? rule)
    {
        if (rule is null || SelectedProfile is not { } profile)
        {
            return;
        }

        if (rule.Type == TunnelType.Remote)
        {
            _ = _dialogs.ShowErrorAsync("리버스(-R) 터널은 서버 쪽에 포트가 열리는 방식이라 PC에서 열 클라이언트가 없습니다.");
            return;
        }

        if (!rule.IsActive)
        {
            AppendLog("주의: 이 터널은 아직 활성 상태가 아닙니다. 먼저 [연결]을 누르세요.");
        }

        try
        {
            AppendLog($"클라이언트 실행: {ClientLauncher.Launch(rule, profile)}");
        }
        catch (InvalidOperationException ex)
        {
            AppendLog(ex.Message, isError: true);
            _ = _dialogs.ShowErrorAsync(ex.Message);
        }
    }

    // ---------- Connection ----------
    private bool CanConnect() => IsIdle && SelectedProfile is not null;

    [RelayCommand(CanExecute = nameof(CanConnect))]
    private Task ConnectAsync() => ConnectCoreAsync();

    private bool CanDisconnect() => !IsIdle;

    [RelayCommand(CanExecute = nameof(CanDisconnect))]
    private Task DisconnectAsync() => DisconnectCoreAsync();

    /// <summary>The single header button: Connect, Cancel, or Disconnect depending on state.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task ToggleConnectionAsync() => IsIdle ? ConnectCoreAsync() : DisconnectCoreAsync();

    private async Task ConnectCoreAsync()
    {
        if (!IsIdle || SelectedProfile is not { } profile)
        {
            return;
        }

        if (Validate(profile) is { } error)
        {
            await _dialogs.ShowErrorAsync(error);
            return;
        }

        SaveProfiles();
        _lastSessionError = null;

        var session = new TunnelSession(profile, _dialogs.ConfirmHostKey);
        session.Log += (message, isError) =>
        {
            if (isError)
            {
                _lastSessionError = message;
            }

            AppendLog(message, isError);
        };
        session.StateChanged += s => OnSessionStateChanged(session, s);
        session.HostKeyTrusted += SaveProfiles;
        _session = session;
        State = SessionState.Connecting;

        try
        {
            var active = await session.StartAsync();
            foreach (var rule in active.Where(r => r.AutoLaunch && r.Type != TunnelType.Remote))
            {
                LaunchClient(rule);
            }
        }
        catch (OperationCanceledException)
        {
            // Cancelled from the header button or the tray.
        }
        catch (TunnelException ex)
        {
            AppendLog($"연결 실패: {ex.Message}", isError: true);
            if (ReferenceEquals(_session, session))
            {
                _session = null;
                State = SessionState.Disconnected;
            }

            session.Dispose();
            await _dialogs.ShowErrorAsync(ex.Message);
        }
    }

    private async Task DisconnectCoreAsync()
    {
        var session = _session;
        _session = null;
        State = SessionState.Disconnected;
        if (session is null)
        {
            return;
        }

        AppendLog("연결 해제 중...");
        await Task.Run(session.Stop);
        session.Dispose();
        AppendLog("연결을 해제했습니다.");
    }

    private void OnSessionStateChanged(TunnelSession session, SessionState state)
    {
        if (!ReferenceEquals(session, _session))
        {
            return; // Stale event from a session that was already stopped.
        }

        var previous = State;
        if (state == SessionState.Disconnected)
        {
            // The session ended by itself (connection lost without auto-reconnect, or reconnect gave up).
            _session = null;
            session.Dispose();
        }

        State = state;

        var message = (previous, state) switch
        {
            (SessionState.Connected, SessionState.Reconnecting) => "연결이 끊어져 재연결을 시도합니다.",
            (SessionState.Reconnecting, SessionState.Connected) => "다시 연결되었습니다.",
            (SessionState.Reconnecting, SessionState.Disconnected) => $"재연결을 중단했습니다: {_lastSessionError ?? "알 수 없는 오류"}",
            (SessionState.Connected, SessionState.Disconnected) => "서버와의 연결이 끊어졌습니다.",
            _ => null,
        };
        if (message is not null)
        {
            Notification?.Invoke(message);
        }
    }

    /// <summary>Called on application exit.</summary>
    public void Shutdown()
    {
        var session = _session;
        _session = null;
        if (session is not null)
        {
            Task.Run(session.Stop).Wait(TimeSpan.FromSeconds(3));
            session.Dispose();
        }

        SaveProfiles();
    }

    // ---------- Theme and settings (R13) ----------
    [RelayCommand]
    private void SetTheme(ThemePreference theme) => Theme = theme;

    partial void OnThemeChanged(ThemePreference value)
    {
        _settings.Theme = value;
        _settingsStore.Save(_settings);
    }

    [RelayCommand]
    private void OpenDataFolder() =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{DataDirectory}\"") { UseShellExecute = true });

    // ---------- Log (R11) ----------
    partial void OnIsLogExpandedChanged(bool value)
    {
        if (value)
        {
            UnreadLogCount = 0;
        }
    }

    [RelayCommand]
    private void ClearLog()
    {
        _log.Clear();
        LogText = string.Empty;
        LastLogLine = string.Empty;
        UnreadLogCount = 0;
    }

    [RelayCommand]
    private void CopyLog()
    {
        try
        {
            Clipboard.SetText(LogText);
        }
        catch (ExternalException)
        {
            // Clipboard can be locked by another process; not worth interrupting the user.
        }
    }

    /// <param name="isError">Errors expand the log automatically (§6.0).</param>
    public void AppendLog(string message, bool isError = false)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        _log.AppendLine(line);
        if (_log.Length > MaxLogLength)
        {
            _log.Remove(0, _log.Length - MaxLogLength / 2);
        }

        LogText = _log.ToString();
        LastLogLine = line;
        if (isError)
        {
            IsLogExpanded = true;
        }
        else if (!IsLogExpanded)
        {
            UnreadLogCount++;
        }
    }

    // ---------- Auto-save (D14) ----------
    private void Track(ServerProfile profile)
    {
        profile.PropertyChanged += OnProfilePropertyChanged;
        profile.Tunnels.CollectionChanged += OnTunnelsChanged;
        foreach (var rule in profile.Tunnels)
        {
            rule.PropertyChanged += OnTunnelPropertyChanged;
        }
    }

    private void Untrack(ServerProfile profile)
    {
        profile.PropertyChanged -= OnProfilePropertyChanged;
        profile.Tunnels.CollectionChanged -= OnTunnelsChanged;
        foreach (var rule in profile.Tunnels)
        {
            rule.PropertyChanged -= OnTunnelPropertyChanged;
        }
    }

    private void OnProfilesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (ServerProfile profile in e.OldItems ?? Array.Empty<ServerProfile>())
        {
            Untrack(profile);
        }

        foreach (ServerProfile profile in e.NewItems ?? Array.Empty<ServerProfile>())
        {
            Track(profile);
        }

        SaveProfiles();
    }

    private void OnTunnelsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (TunnelRule rule in e.OldItems ?? Array.Empty<TunnelRule>())
        {
            rule.PropertyChanged -= OnTunnelPropertyChanged;
        }

        foreach (TunnelRule rule in e.NewItems ?? Array.Empty<TunnelRule>())
        {
            rule.PropertyChanged += OnTunnelPropertyChanged;
        }

        RefreshHeader();
        SaveProfiles();
    }

    private void OnProfilePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is { } name && DebouncedProfileProperties.Contains(name))
        {
            _autoSaveTimer.Stop();
            _autoSaveTimer.Start();
        }
        else if (e.PropertyName is { } immediate && ImmediateProfileProperties.Contains(immediate))
        {
            SaveProfiles();
        }
    }

    private void OnTunnelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(TunnelRule.Enabled):
                RefreshHeader();
                SaveProfiles();
                break;
            case nameof(TunnelRule.Status):
                RefreshHeader();
                break;
        }
    }

    private void RefreshHeader()
    {
        OnPropertyChanged(nameof(StatusKind));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(FailedTunnelsText));
    }

    /// <summary>Saves now and cancels any pending debounced save.</summary>
    private void SaveProfiles()
    {
        _autoSaveTimer.Stop();
        _profileStore.Save(Profiles);
    }

    // ---------- Helpers ----------
    private static int NextFreeListenPort(ServerProfile profile, int start)
    {
        var used = profile.Tunnels.Select(t => t.ListenPort).ToHashSet();
        var port = Math.Clamp(start, 1, 65535);
        while (used.Contains(port) && port < 65535)
        {
            port++;
        }

        return port;
    }

    private static ServerProfile CreateDefaultProfile(string name)
    {
        var profile = new ServerProfile { Name = name };
        profile.Tunnels.Add(new TunnelRule
        {
            Type = TunnelType.Local,
            ListenPort = 8080,
            TargetHost = "localhost",
            TargetPort = 80,
            LaunchCommand = "http://localhost:{port}",
        });
        return profile;
    }

    private static bool IsValidPort(int port) => port is >= 1 and <= 65535;

    private static string? Validate(ServerProfile p)
    {
        if (string.IsNullOrWhiteSpace(p.Host))
        {
            return "호스트(IP 또는 도메인)를 입력하세요.";
        }

        if (!IsValidPort(p.SshPort))
        {
            return "SSH 포트는 1~65535 범위여야 합니다.";
        }

        if (string.IsNullOrWhiteSpace(p.Username))
        {
            return "아이디를 입력하세요.";
        }

        if (string.IsNullOrEmpty(p.Password))
        {
            return "비밀번호를 입력하세요.";
        }

        var enabled = p.Tunnels.Where(t => t.Enabled).ToList();
        if (enabled.Count == 0)
        {
            return "사용할 터널을 하나 이상 체크하세요.";
        }

        foreach (var t in enabled)
        {
            if (!IsValidPort(t.ListenPort))
            {
                return $"수신 포트가 올바르지 않습니다: {t.ListenPort}";
            }

            if (t.Type != TunnelType.Dynamic && (string.IsNullOrWhiteSpace(t.TargetHost) || !IsValidPort(t.TargetPort)))
            {
                return $"대상 호스트/포트가 올바르지 않습니다: {t.Summary}";
            }
        }

        var duplicate = enabled
            .GroupBy(t => (OnServer: t.Type == TunnelType.Remote, t.ListenPort))
            .FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
        {
            var side = duplicate.Key.OnServer ? "서버" : "PC";
            return $"{side} 수신 포트 {duplicate.Key.ListenPort}이(가) 여러 터널에서 중복됩니다.";
        }

        return null;
    }
}
