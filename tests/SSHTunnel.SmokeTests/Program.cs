// End-to-end smoke test for TunnelSession against a local fake SSH server.
// Requires: SSH server on 127.0.0.1:2222 (control 2223), second server with a different host key on 2224,
// HTTP server on 127.0.0.1:18080 returning "hello-from-server". Credentials: tester / test-password.
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using SSHTunnel.Models;
using SSHTunnel.Services;

if (args.Contains("ui")) return UiCheck.Run();

var failures = 0;
void Check(bool ok, string name)
{
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}");
    if (!ok) failures++;
}

static async Task<string> GetAsync(string url, IWebProxy? proxy = null)
{
    using var http = new HttpClient(new HttpClientHandler { Proxy = proxy, UseProxy = proxy is not null }) { Timeout = TimeSpan.FromSeconds(5) };
    return (await http.GetStringAsync(url)).Trim();
}

ServerProfile Profile(int port, string password = "test-password") => new()
{
    Host = "127.0.0.1", SshPort = port, Username = "tester", Password = password, AutoReconnect = true,
};

// 1. Wrong password
{
    var p = Profile(2222, "wrong");
    p.Tunnels.Add(new TunnelRule { ListenPort = 18081, TargetPort = 18080 });
    using var s = new TunnelSession(p, _ => true);
    var msg = "";
    try { await s.StartAsync(); } catch (TunnelException ex) { msg = ex.Message; }
    Check(msg.StartsWith("인증 실패"), $"wrong password rejected -> '{msg}'");
}

// 2. Host key rejected by user
{
    var p = Profile(2222);
    p.Tunnels.Add(new TunnelRule { ListenPort = 18081, TargetPort = 18080 });
    using var s = new TunnelSession(p, _ => false);
    var msg = "";
    try { await s.StartAsync(); } catch (TunnelException ex) { msg = ex.Message; }
    Check(msg.Contains("호스트 키를 신뢰하지 않아"), $"rejected host key aborts -> '{msg}'");
    Check(p.TrustedHostKey is null, "rejected host key not stored");
}

// 3-7. Full session
var profile = Profile(2222);
var local = new TunnelRule { Type = TunnelType.Local, ListenPort = 18081, TargetHost = "localhost", TargetPort = 18080 };
var socks = new TunnelRule { Type = TunnelType.Dynamic, ListenPort = 18082 };
var remote = new TunnelRule { Type = TunnelType.Remote, ListenPort = 18083, TargetHost = "127.0.0.1", TargetPort = 18080 };
var busy = new TunnelRule { Type = TunnelType.Local, ListenPort = 18084, TargetPort = 18080 };
var disabled = new TunnelRule { Type = TunnelType.Local, ListenPort = 18085, TargetPort = 18080, Enabled = false };
foreach (var r in new[] { local, socks, remote, busy, disabled }) profile.Tunnels.Add(r);

using var blocker = new TcpListener(IPAddress.Loopback, 18084);
blocker.Start();

HostKeyCheck? prompt = null;
var states = new List<SessionState>();
var session = new TunnelSession(profile, c => { prompt = c; return true; });
session.StateChanged += st => { lock (states) states.Add(st); };
session.Log += (m, isError) => Console.WriteLine($"      log{(isError ? "!" : ":")} {m}");

var active = await session.StartAsync();
Check(prompt is { PreviousFingerprint: null }, "first-use host key prompt shown");
Check(profile.TrustedHostKey == prompt?.Fingerprint, "accepted host key stored in profile");
Check(active.Count == 3 && !active.Contains(busy) && !active.Contains(disabled), $"3 tunnels active, busy/disabled excluded (got {active.Count})");
Check(busy.Status == TunnelStatus.Error && busy.StatusText.Contains("사용 중"), $"port conflict reported -> '{busy.StatusText}'");

Check(await GetAsync("http://127.0.0.1:18081/") == "hello-from-server", "-L local forward serves HTTP");
Check(await GetAsync("http://127.0.0.1:18080/", new WebProxy("socks5://127.0.0.1:18082")) == "hello-from-server", "-D SOCKS5 proxy works");
Check(await GetAsync("http://127.0.0.1:18083/") == "hello-from-server", "-R remote forward serves HTTP");

// 8. Drop connection on server side -> auto reconnect
using (var c = new TcpClient()) await c.ConnectAsync("127.0.0.1", 2223);
var deadline = DateTime.UtcNow.AddSeconds(30);
string? afterReconnect = null;
while (DateTime.UtcNow < deadline)
{
    await Task.Delay(1000);
    bool reconnected;
    lock (states) reconnected = states.Contains(SessionState.Reconnecting) && states[^1] == SessionState.Connected;
    if (!reconnected) continue;
    try { afterReconnect = await GetAsync("http://127.0.0.1:18081/"); break; } catch { }
}
Check(afterReconnect == "hello-from-server", "auto reconnect restores -L tunnel");
Check(local.Status == TunnelStatus.Active, "tunnel status active after reconnect");

session.Stop();
session.Dispose();
var closed = false;
try { await GetAsync("http://127.0.0.1:18081/"); } catch { closed = true; }
Check(closed, "port closed after Stop");
Check(local.Status == TunnelStatus.Idle, "tunnel status idle after Stop");

// 9. Changed host key detected (same profile, different server key)
{
    profile.SshPort = 2224;
    HostKeyCheck? changed = null;
    using var s = new TunnelSession(profile, c => { changed = c; return false; });
    try { await s.StartAsync(); } catch (TunnelException) { }
    Check(changed?.PreviousFingerprint is not null && changed.PreviousFingerprint != changed.Fingerprint, "host key change detected with previous fingerprint");
}

// 10. Profile persistence with DPAPI
{
    var store = new ProfileStore();
    var tmpFile = store.FilePath;
    Check(CredentialProtector.Unprotect(CredentialProtector.Protect("test-password")) == "test-password", "DPAPI round trip");
    Check(!File.Exists(tmpFile) || !File.ReadAllText(tmpFile).Contains("test-password"), "no plain password in profiles.json");
}

Console.WriteLine(failures == 0 ? "\nALL PASSED" : $"\n{failures} FAILED");
return failures == 0 ? 0 : 1;
