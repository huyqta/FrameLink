using FrameLink.Core.Connectors;
using FrameLink.Core.Logging;
using FrameLink.Core.Models;
using FrameLink.Core.Net;
using FrameLink.Core.Protocol;
using FrameLink.Core.Security;
using FrameLink.Core.Storage;

namespace FrameLink.Core.Services;

public sealed class TvSessionOptions
{
    public TimeSpan PingInterval { get; init; } = TimeSpan.FromSeconds(10);
    public int FailuresBeforeReconnect { get; init; } = 3;
    public TimeSpan[] Backoff { get; init; } =
        { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(30) };
    /// <summary>Thời gian tối đa giữ lệnh trong hàng đợi khi TV tắt (sau khi gửi WoL).</summary>
    public TimeSpan OfflineCommandWait { get; init; } = TimeSpan.FromSeconds(20);
    public bool UseTls { get; init; } = true;
    public int RestPort { get; init; } = 8001;
    public int WsPort { get; init; } = 8002;
}

/// <summary>
/// Quản lý vòng đời kết nối tới MỘT TV (mục 4.4): Connected ⇄ Reconnecting → Offline / Unauthorized.
/// Ping REST mỗi 10 giây; mất 3 lần liên tiếp → Reconnecting với backoff 1→2→4→8→30 giây.
/// Lệnh gửi khi TV Offline: tự gửi Wake-on-LAN rồi chờ tối đa 20 giây.
/// </summary>
public sealed class TvSession : IAsyncDisposable
{
    private readonly TvRepository _tvs;
    private readonly ISecretStore _secrets;
    private readonly TvSessionOptions _opt;
    private readonly Func<TvEndpoint, string?, ITvConnector> _factory;
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private Task? _monitor;
    private int _failures;
    private TvConnectionState _state = TvConnectionState.Discovered;

    public TvProfile Profile { get; private set; }
    public ITvConnector Connector { get; private set; }
    public int? LatencyMs { get; private set; }
    public TvDeviceInfo? LastInfo { get; private set; }

    public TvConnectionState State
    {
        get => _state;
        private set
        {
            if (_state == value) return;
            _state = value;
            Log.Info($"TV {Profile.DisplayName}: {value}");
            StateChanged?.Invoke(this, value);
        }
    }

    public event Action<TvSession, TvConnectionState>? StateChanged;

    public TvSession(TvProfile profile, TvRepository tvs, ISecretStore secrets, TvSessionOptions? options = null,
        Func<TvEndpoint, string?, ITvConnector>? connectorFactory = null)
    {
        Profile = profile;
        _tvs = tvs;
        _secrets = secrets;
        _opt = options ?? new TvSessionOptions();
        _factory = connectorFactory ?? ((ep, cert) => new SamsungTvConnector(ep, cert));
        Connector = CreateConnector();
    }

    private ITvConnector CreateConnector()
    {
        var c = _factory(new TvEndpoint(Profile.Ip, _opt.RestPort, _opt.WsPort, _opt.UseTls), Profile.CertSha256);
        c.Disconnected += _err => { if (!_cts.IsCancellationRequested) _ = Task.Run(() => TryConnectAsync(CancellationToken.None)); };
        return c;
    }

    private string? Token => Profile.TokenRef is null ? null : _secrets.Get(Profile.TokenRef);

    /// <summary>Thử kết nối ngay rồi chạy vòng giám sát nền.</summary>
    public async Task StartAsync(CancellationToken ct = default)
    {
        await TryConnectAsync(ct).ConfigureAwait(false);
        _monitor ??= Task.Run(MonitorLoopAsync);
    }

    /// <summary>Kết nối kênh remote nếu TV đang online. Trả true khi Connected.</summary>
    public async Task<bool> TryConnectAsync(CancellationToken ct)
    {
        await _connectLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (State == TvConnectionState.Unauthorized) return false;
            var latency = await Connector.PingAsync(ct).ConfigureAwait(false);
            LatencyMs = latency;
            if (latency is null)
            {
                if (State is TvConnectionState.Connected or TvConnectionState.Discovered) State = TvConnectionState.Offline;
                return false;
            }
            if (Connector.IsConnected)
            {
                State = TvConnectionState.Connected;
                return true;
            }

            var newToken = await Connector.ConnectAsync(Token, ct).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(newToken) && newToken != Token && Profile.TokenRef is not null)
                _secrets.Set(Profile.TokenRef, newToken);

            LastInfo = await Connector.GetDeviceInfoAsync(ct).ConfigureAwait(false);
            _failures = 0;
            State = TvConnectionState.Connected;
            return true;
        }
        catch (TvUnauthorizedException)
        {
            State = TvConnectionState.Unauthorized;
            return false;
        }
        catch (TvCertificateMismatchException ex)
        {
            Log.Warn(ex.Message);
            State = TvConnectionState.Unauthorized;
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warn($"Kết nối TV thất bại: {ex.Message}");
            if (State == TvConnectionState.Connected) State = TvConnectionState.Reconnecting;
            return false;
        }
        finally
        {
            _connectLock.Release();
        }
    }

    private async Task MonitorLoopAsync()
    {
        var ct = _cts.Token;
        var backoffIndex = 0;
        while (!ct.IsCancellationRequested)
        {
            TimeSpan delay = _opt.PingInterval;
            try
            {
                if (State == TvConnectionState.Unauthorized)
                {
                    delay = _opt.PingInterval;
                }
                else if (State is TvConnectionState.Connected)
                {
                    var latency = await Connector.PingAsync(ct).ConfigureAwait(false);
                    LatencyMs = latency;
                    if (latency is null)
                    {
                        if (++_failures >= _opt.FailuresBeforeReconnect)
                        {
                            State = TvConnectionState.Reconnecting;
                            backoffIndex = 0;
                            delay = _opt.Backoff[0];
                        }
                    }
                    else
                    {
                        _failures = 0;
                        if (!Connector.IsConnected) await TryConnectAsync(ct).ConfigureAwait(false);
                    }
                }
                else
                {
                    // Reconnecting / Offline / Discovered: thử lại theo backoff
                    if (await TryConnectAsync(ct).ConfigureAwait(false))
                    {
                        backoffIndex = 0;
                    }
                    else
                    {
                        if (State == TvConnectionState.Reconnecting && backoffIndex >= _opt.Backoff.Length - 1)
                            State = TvConnectionState.Offline;
                        delay = _opt.Backoff[Math.Min(backoffIndex, _opt.Backoff.Length - 1)];
                        backoffIndex++;
                    }
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { Log.Warn($"Vòng giám sát TV: {ex.Message}"); }

            try { await Task.Delay(delay, ct).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>Gửi Wake-on-LAN tới TV (cần wifiMac và tuỳ chọn "Bật bằng thiết bị di động" trên TV).</summary>
    public Task WakeAsync(CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(Profile.WifiMac))
            throw new TvNotSupportedException("Wake-on-LAN", "Chưa biết địa chỉ MAC Wi-Fi của TV; hãy kết nối khi TV đang bật một lần.");
        return WakeOnLan.SendAsync(Profile.WifiMac, Profile.Ip, ct);
    }

    /// <summary>
    /// Chạy một lệnh trên TV. Nếu TV đang Offline: gửi WoL và giữ lệnh tối đa OfflineCommandWait.
    /// </summary>
    public async Task<T> RunAsync<T>(Func<ITvConnector, CancellationToken, Task<T>> action, CancellationToken ct = default)
    {
        if (State == TvConnectionState.Unauthorized) throw new TvUnauthorizedException();
        if (!Connector.IsConnected && !await TryConnectAsync(ct).ConfigureAwait(false))
        {
            if (State == TvConnectionState.Unauthorized) throw new TvUnauthorizedException();
            if (!string.IsNullOrEmpty(Profile.WifiMac))
            {
                Log.Info("TV ngoại tuyến → gửi Wake-on-LAN và xếp lệnh vào hàng đợi");
                await WakeAsync(ct).ConfigureAwait(false);
            }
            var deadline = DateTime.UtcNow + _opt.OfflineCommandWait;
            var connected = false;
            while (DateTime.UtcNow < deadline)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(1500, _opt.OfflineCommandWait.TotalMilliseconds / 4)), ct).ConfigureAwait(false);
                if (await TryConnectAsync(ct).ConfigureAwait(false)) { connected = true; break; }
            }
            if (!connected) throw new TvOfflineException();
        }
        return await action(Connector, ct).ConfigureAwait(false);
    }

    public Task RunAsync(Func<ITvConnector, CancellationToken, Task> action, CancellationToken ct = default) =>
        RunAsync<bool>(async (c, t) => { await action(c, t).ConfigureAwait(false); return true; }, ct);

    /// <summary>Lưu capabilities connector học được (ví dụ launch_ws=false) vào DB.</summary>
    public void PersistCapabilities()
    {
        if (Connector is SamsungTvConnector s)
        {
            var caps = Profile.Capabilities;
            caps.Remote |= s.Capabilities.Remote;
            caps.AppList |= s.Capabilities.AppList;
            caps.LaunchWs = s.Capabilities.LaunchWs ?? caps.LaunchWs;
            caps.LaunchRest = s.Capabilities.LaunchRest ?? caps.LaunchRest;
            _tvs.UpdateCapabilities(Profile.DeviceId, caps);
        }
    }

    /// <summary>Đổi IP (khi DHCP cấp IP mới) và tạo lại connector.</summary>
    public async Task UpdateIpAsync(string ip)
    {
        _tvs.UpdateIp(Profile.DeviceId, ip);
        Profile.Ip = ip;
        await Connector.DisposeAsync().ConfigureAwait(false);
        Connector = CreateConnector();
        State = TvConnectionState.Discovered;
    }

    public void Reload() => Profile = _tvs.Get(Profile.DeviceId) ?? Profile;

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        if (_monitor is not null) { try { await _monitor.ConfigureAwait(false); } catch { } }
        await Connector.DisposeAsync().ConfigureAwait(false);
        _cts.Dispose();
    }
}
