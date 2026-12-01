using System.Net.Sockets;
using SSHTunnel.Models;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace SSHTunnel.Services;

public enum SessionState
{
    Disconnected,
    Connecting,
    Connected,
    Reconnecting,
}

public sealed record HostKeyCheck(string Host, string KeyType, string Fingerprint, string? PreviousFingerprint);

public sealed class TunnelException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// One SSH connection to a server plus its port forwards. Handles host key verification
/// (trust on first use), keep-alive and automatic reconnection.
/// Events are raised on the SynchronizationContext that created the session (the UI thread).
/// </summary>
public sealed class TunnelSession : IDisposable
{
    private static readonly TimeSpan MonitorInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan InitialBackoff = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(60);

    private readonly ServerProfile _profile;
    private readonly string _password;
    private readonly IReadOnlyList<TunnelRule> _rules;
    private readonly Func<HostKeyCheck, bool> _confirmHostKey;
    private readonly SynchronizationContext? _ui;
    private readonly CancellationTokenSource _cts = new();
    private readonly object _gate = new();
    private SshClient? _client;
    private volatile bool _hostKeyRejected;

    public TunnelSession(ServerProfile profile, Func<HostKeyCheck, bool> confirmHostKey)
    {
        _profile = profile;
        _password = profile.Password;
        _rules = profile.Tunnels.Where(t => t.Enabled).ToList();
        _confirmHostKey = confirmHostKey;
        _ui = SynchronizationContext.Current;
    }

    /// <summary>Log line and whether it is an error the user should look at.</summary>
    public event Action<string, bool>? Log;

    public event Action<SessionState>? StateChanged;

    /// <summary>Raised when the user accepted a new host key; the profile should be saved.</summary>
    public event Action? HostKeyTrusted;

    /// <summary>Connects and starts forwards. Throws <see cref="TunnelException"/> on failure.</summary>
    /// <returns>Rules whose forward started successfully.</returns>
    public async Task<IReadOnlyList<TunnelRule>> StartAsync()
    {
        RaiseState(SessionState.Connecting);
        var active = await ConnectAsync(_cts.Token).ConfigureAwait(false);
        _ = Task.Run(() => MonitorAsync(_cts.Token));
        return active;
    }

    /// <summary>Stops forwards and disconnects. Blocking; call off the UI thread.</summary>
    public void Stop()
    {
        _cts.Cancel();
        TeardownClient();
        SetAllRuleStatus(TunnelStatus.Idle);
        RaiseState(SessionState.Disconnected);
    }

    public void Dispose()
    {
        _cts.Cancel();
        TeardownClient();
    }

    private async Task<IReadOnlyList<TunnelRule>> ConnectAsync(CancellationToken ct)
    {
        _hostKeyRejected = false;
        var client = new SshClient(BuildConnectionInfo())
        {
            KeepAliveInterval = TimeSpan.FromSeconds(15),
        };
        client.HostKeyReceived += OnHostKeyReceived;
        client.ErrorOccurred += (_, e) => Write($"SSH 오류: {e.Exception.Message}");

        Write($"{_profile.Username}@{_profile.Host}:{_profile.SshPort} 접속 중...");
        try
        {
            await client.ConnectAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            client.Dispose();
            throw;
        }
        catch (Exception ex)
        {
            client.Dispose();
            throw new TunnelException(Describe(ex), ex);
        }

        lock (_gate)
        {
            if (ct.IsCancellationRequested)
            {
                client.Dispose();
                ct.ThrowIfCancellationRequested();
            }

            _client = client;
        }

        Write("SSH 연결 성공");
        var active = StartForwards(client);
        RaiseState(SessionState.Connected);
        return active;
    }

    private ConnectionInfo BuildConnectionInfo()
    {
        // OpenSSH servers may offer either "password" or "keyboard-interactive"; support both.
        var password = new PasswordAuthenticationMethod(_profile.Username, _password);
        var keyboard = new KeyboardInteractiveAuthenticationMethod(_profile.Username);
        keyboard.AuthenticationPrompt += (_, e) =>
        {
            foreach (var prompt in e.Prompts)
            {
                prompt.Response = _password;
            }
        };

        return new ConnectionInfo(_profile.Host.Trim(), _profile.SshPort, _profile.Username.Trim(), password, keyboard)
        {
            Timeout = TimeSpan.FromSeconds(10),
        };
    }

    private void OnHostKeyReceived(object? sender, HostKeyEventArgs e)
    {
        var fingerprint = e.FingerPrintSHA256;
        if (string.Equals(_profile.TrustedHostKey, fingerprint, StringComparison.Ordinal))
        {
            e.CanTrust = true;
            return;
        }

        var accepted = _confirmHostKey(new HostKeyCheck(_profile.Host, e.HostKeyName, fingerprint, _profile.TrustedHostKey));
        if (accepted)
        {
            _profile.TrustedHostKey = fingerprint;
            Write($"호스트 키를 신뢰 목록에 등록했습니다 (SHA256:{fingerprint})");
            Post(() => HostKeyTrusted?.Invoke());
        }
        else
        {
            _hostKeyRejected = true;
        }

        e.CanTrust = accepted;
    }

    private List<TunnelRule> StartForwards(SshClient client)
    {
        var active = new List<TunnelRule>();
        foreach (var rule in _rules)
        {
            ForwardedPort? port = null;
            try
            {
                port = rule.Type switch
                {
                    TunnelType.Local => new ForwardedPortLocal(rule.BindAddress, (uint)rule.ListenPort, rule.TargetHost.Trim(), (uint)rule.TargetPort),
                    TunnelType.Remote => new ForwardedPortRemote(rule.BindAddress, (uint)rule.ListenPort, rule.TargetHost.Trim(), (uint)rule.TargetPort),
                    _ => new ForwardedPortDynamic(rule.BindAddress, (uint)rule.ListenPort),
                };
                client.AddForwardedPort(port);
                port.Start();
                port.Exception += (_, e) => Write($"[{rule.Summary}] {e.Exception.Message}");

                active.Add(rule);
                Post(() => rule.SetStatus(TunnelStatus.Active));
                Write($"터널 시작: {rule.Summary}");
            }
            catch (Exception ex)
            {
                if (port is not null && client.ForwardedPorts.Contains(port))
                {
                    client.RemoveForwardedPort(port);
                }

                var reason = ex is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse or SocketError.AccessDenied }
                    ? $"포트 {rule.ListenPort}을(를) 이미 다른 프로그램이 사용 중입니다"
                    : ex.Message;
                Post(() => rule.SetStatus(TunnelStatus.Error, reason));
                Write($"터널 실패: {rule.Summary} - {reason}", isError: true);
            }
        }

        return active;
    }

    private async Task MonitorAsync(CancellationToken ct)
    {
        try
        {
            while (true)
            {
                await Task.Delay(MonitorInterval, ct).ConfigureAwait(false);

                SshClient? current;
                lock (_gate)
                {
                    current = _client;
                }

                if (current?.IsConnected == true)
                {
                    continue;
                }

                TeardownClient();
                if (!_profile.AutoReconnect)
                {
                    Write("서버와의 연결이 끊어졌습니다.");
                    SetAllRuleStatus(TunnelStatus.Idle);
                    RaiseState(SessionState.Disconnected);
                    return;
                }

                Write("연결이 끊어졌습니다. 재연결을 시도합니다...");
                RaiseState(SessionState.Reconnecting);
                SetAllRuleStatus(TunnelStatus.Reconnecting);

                var backoff = InitialBackoff;
                while (true)
                {
                    try
                    {
                        await ConnectAsync(ct).ConfigureAwait(false);
                        break;
                    }
                    catch (TunnelException ex) when (_hostKeyRejected || ex.InnerException is SshAuthenticationException)
                    {
                        Write($"재연결 중단: {ex.Message}", isError: true);
                        SetAllRuleStatus(TunnelStatus.Idle);
                        RaiseState(SessionState.Disconnected);
                        return;
                    }
                    catch (TunnelException ex)
                    {
                        Write($"재연결 실패: {ex.Message} ({backoff.TotalSeconds:0}초 후 재시도)");
                        await Task.Delay(backoff, ct).ConfigureAwait(false);
                        backoff = TimeSpan.FromSeconds(Math.Min(backoff.TotalSeconds * 2, MaxBackoff.TotalSeconds));
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped by the user.
        }
    }

    private void TeardownClient()
    {
        SshClient? client;
        lock (_gate)
        {
            client = _client;
            _client = null;
        }

        if (client is null)
        {
            return;
        }

        foreach (var port in client.ForwardedPorts.ToList())
        {
            try
            {
                port.Stop();
            }
            catch
            {
                // Connection may already be gone.
            }
        }

        try
        {
            client.Disconnect();
        }
        catch
        {
            // Ignore errors on a dead connection.
        }

        client.Dispose();
    }

    private string Describe(Exception ex) => ex switch
    {
        SshAuthenticationException => "인증 실패: 아이디 또는 비밀번호를 확인하세요. (서버의 sshd에서 PasswordAuthentication이 꺼져 있을 수도 있습니다)",
        SocketException se => $"서버에 연결할 수 없습니다 ({se.SocketErrorCode}). IP, SSH 포트, 네트워크 상태를 확인하세요.",
        SshOperationTimeoutException => "연결 시간이 초과되었습니다. IP와 SSH 포트를 확인하세요.",
        SshConnectionException when _hostKeyRejected => "호스트 키를 신뢰하지 않아 연결을 취소했습니다.",
        _ => ex.Message,
    };

    private void SetAllRuleStatus(TunnelStatus status)
    {
        foreach (var rule in _rules)
        {
            Post(() => rule.SetStatus(status));
        }
    }

    private void Write(string message, bool isError = false) => Post(() => Log?.Invoke(message, isError));

    private void RaiseState(SessionState state) => Post(() => StateChanged?.Invoke(state));

    private void Post(Action action)
    {
        if (_ui is null)
        {
            action();
        }
        else
        {
            _ui.Post(_ => action(), null);
        }
    }
}
