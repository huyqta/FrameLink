using System.Diagnostics;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FrameLink.Core.Logging;
using FrameLink.Core.Models;
using FrameLink.Core.Protocol;

namespace FrameLink.Core.Connectors;

/// <summary>
/// Connector chính cho Samsung Tizen TV: WebSocket kênh samsung.remote.control (cổng 8002)
/// + REST /api/v2 (cổng 8001). Giao thức do cộng đồng phân tích ngược (samsungtvws, Home Assistant).
/// </summary>
public sealed class SamsungTvConnector : ITvConnector
{
    public const string ClientName = "FrameLink";
    private static readonly TimeSpan PairingTimeout = TimeSpan.FromSeconds(30);

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private TvChannel? _remote;
    private string? _pinnedCert;

    public TvEndpoint Endpoint { get; }
    public bool IsConnected => _remote?.IsOpen == true;
    public string? ObservedCertSha256 => _remote?.ObservedCertSha256;
    public event Action<Exception?>? Disconnected;

    /// <summary>Gọi khi TV xác nhận / từ chối WS launch, để lõi ghi lại capability.</summary>
    public TvCapabilities Capabilities { get; } = new();

    /// <summary>appId trình duyệt; đổi được nếu model mới dùng ID khác.</summary>
    public string BrowserAppId { get; set; } = "org.tizen.browser";

    public SamsungTvConnector(TvEndpoint endpoint, string? pinnedCertSha256 = null, HttpClient? http = null)
    {
        Endpoint = endpoint;
        _pinnedCert = pinnedCertSha256;
        _ownsHttp = http is null;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
    }

    public static string EncodeName(string name) => Convert.ToBase64String(Encoding.UTF8.GetBytes(name));

    public Uri BuildChannelUri(string channel, string? token)
    {
        var url = $"{Endpoint.WsScheme}://{Endpoint.Host}:{Endpoint.WsPort}/api/v2/channels/{channel}?name={Uri.EscapeDataString(EncodeName(ClientName))}";
        if (!string.IsNullOrEmpty(token)) url += $"&token={Uri.EscapeDataString(token)}";
        return new Uri(url);
    }

    // ───────────────────────── Kết nối & ghép đôi ─────────────────────────

    public async Task<string?> ConnectAsync(string? token, CancellationToken ct = default)
    {
        if (_remote is not null) await _remote.DisposeAsync().ConfigureAwait(false);
        var ch = new TvChannel();
        var first = ch.Expect(m =>
            TvChannel.IsEvent(m, "ms.channel.connect") ||
            TvChannel.IsEvent(m, "ms.channel.unauthorized") ||
            TvChannel.IsEvent(m, "ms.channel.timeOut"), PairingTimeout, ct);

        try
        {
            await ch.ConnectAsync(BuildChannelUri("samsung.remote.control", token), _pinnedCert, ct).ConfigureAwait(false);
        }
        catch
        {
            await ch.DisposeAsync().ConfigureAwait(false);
            _ = first.ContinueWith(t => _ = t.Exception, TaskScheduler.Default); // nuốt exception của waiter
            throw;
        }

        JsonElement msg;
        try
        {
            msg = await first.ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            await ch.DisposeAsync().ConfigureAwait(false);
            throw new TvPairingTimeoutException();
        }

        if (TvChannel.IsEvent(msg, "ms.channel.unauthorized"))
        {
            await ch.DisposeAsync().ConfigureAwait(false);
            throw new TvUnauthorizedException();
        }
        if (TvChannel.IsEvent(msg, "ms.channel.timeOut"))
        {
            await ch.DisposeAsync().ConfigureAwait(false);
            throw new TvPairingTimeoutException();
        }

        _remote = ch;
        _pinnedCert ??= ch.ObservedCertSha256;
        ch.Closed += ex => Disconnected?.Invoke(ex);
        Capabilities.Remote = true;

        string? newToken = token;
        if (msg.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object &&
            data.TryGetProperty("token", out var tk))
        {
            newToken = tk.ValueKind == JsonValueKind.String ? tk.GetString() : tk.GetRawText();
        }
        Log.Info($"Đã kết nối kênh remote tới {Endpoint.Host}");
        return newToken;
    }

    private TvChannel Remote => _remote is { IsOpen: true } r ? r : throw new TvException("Chưa kết nối tới TV.");

    // ───────────────────────── REST ─────────────────────────

    public async Task<TvDeviceInfo?> GetDeviceInfoAsync(CancellationToken ct = default)
    {
        try
        {
            using var doc = JsonDocument.Parse(await _http.GetStringAsync(Endpoint.RestBase, ct).ConfigureAwait(false));
            return ParseDeviceInfo(doc.RootElement);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            Log.Debug($"GET /api/v2 thất bại: {ex.Message}");
            return null;
        }
    }

    internal static TvDeviceInfo ParseDeviceInfo(JsonElement root)
    {
        var d = root.TryGetProperty("device", out var dev) ? dev : root;
        static string? S(JsonElement e, string n) =>
            e.TryGetProperty(n, out var v) ? (v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText()) : null;
        static bool B(string? s) => s is not null && (s.Equals("true", StringComparison.OrdinalIgnoreCase) || s == "1");

        var info = new TvDeviceInfo
        {
            Id = S(d, "id"),
            Name = S(d, "name"),
            ModelName = S(d, "modelName"),
            Model = S(d, "model"),
            FirmwareVersion = S(d, "firmwareVersion"),
            WifiMac = S(d, "wifiMac"),
            Ip = S(d, "ip"),
            PowerState = S(d, "PowerState"),
            FrameTvSupport = B(S(d, "FrameTVSupport")),
            TokenAuthSupport = B(S(d, "TokenAuthSupport")),
            DeveloperMode = B(S(d, "developerMode")),
            Os = S(d, "OS"),
            Resolution = S(d, "resolution"),
            VoiceSupport = B(S(d, "VoiceSupport")),
        };

        // "isSupport" là một chuỗi JSON lồng trong JSON.
        var support = S(root, "isSupport");
        if (!string.IsNullOrEmpty(support))
        {
            try
            {
                using var s = JsonDocument.Parse(support);
                info.TouchPadSupport = B(S(s.RootElement, "remote_touchPad"));
            }
            catch (JsonException) { }
        }
        return info;
    }

    public async Task<int?> PingAsync(CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var resp = await _http.GetAsync(Endpoint.RestBase, ct).ConfigureAwait(false);
            return resp.IsSuccessStatusCode ? (int)sw.ElapsedMilliseconds : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return null;
        }
    }

    public async Task<TvAppStatus?> GetAppStatusAsync(string appId, CancellationToken ct = default)
    {
        try
        {
            using var resp = await _http.GetAsync(new Uri(Endpoint.RestBase, $"applications/{Uri.EscapeDataString(appId)}"), ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            var r = doc.RootElement;
            static bool B(JsonElement e, string n) => e.TryGetProperty(n, out var v) &&
                (v.ValueKind == JsonValueKind.True || (v.ValueKind == JsonValueKind.String && v.GetString() == "true"));
            static string? S(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            return new TvAppStatus(appId, B(r, "running"), B(r, "visible"), S(r, "name"), S(r, "version"));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return null;
        }
    }

    public async Task<bool> CloseAppAsync(string appId, CancellationToken ct = default)
    {
        try
        {
            using var resp = await _http.DeleteAsync(new Uri(Endpoint.RestBase, $"applications/{Uri.EscapeDataString(appId)}"), ct).ConfigureAwait(false);
            return resp.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

    private async Task<bool> RestLaunchAsync(string appId, CancellationToken ct)
    {
        try
        {
            using var resp = await _http.PostAsync(new Uri(Endpoint.RestBase, $"applications/{Uri.EscapeDataString(appId)}"), null, ct).ConfigureAwait(false);
            return resp.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

    // ───────────────────────── Remote WS ─────────────────────────

    private static object RemoteKey(string cmd, string key) => new
    {
        method = "ms.remote.control",
        @params = new { Cmd = cmd, DataOfCmd = key, Option = "false", TypeOfRemote = "SendRemoteKey" },
    };

    public Task SendKeyAsync(string key, CancellationToken ct = default) =>
        Remote.SendAsync(RemoteKey("Click", key), ct);

    public async Task HoldKeyAsync(string key, TimeSpan duration, CancellationToken ct = default)
    {
        await Remote.SendAsync(RemoteKey("Press", key), ct).ConfigureAwait(false);
        try { await Task.Delay(duration, ct).ConfigureAwait(false); }
        finally { await Remote.SendAsync(RemoteKey("Release", key), CancellationToken.None).ConfigureAwait(false); }
    }

    public Task SendTextAsync(string text, CancellationToken ct = default) =>
        Remote.SendAsync(new
        {
            method = "ms.remote.control",
            @params = new
            {
                Cmd = Convert.ToBase64String(Encoding.UTF8.GetBytes(text)),
                DataOfCmd = "base64",
                TypeOfRemote = "SendInputString",
            },
        }, ct);

    public Task MoveCursorAsync(int dx, int dy, CancellationToken ct = default) =>
        Remote.SendAsync(new
        {
            method = "ms.remote.control",
            @params = new
            {
                Cmd = "Move",
                Position = new { x = dx, y = dy, Time = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString() },
                TypeOfRemote = "ProcessMouseDevice",
            },
        }, ct);

    public async Task<IReadOnlyList<TvApp>> GetInstalledAppsAsync(CancellationToken ct = default)
    {
        var wait = Remote.Expect(m => TvChannel.IsEvent(m, "ed.installedApp.get"), TimeSpan.FromSeconds(8), ct);
        await Remote.SendAsync(new
        {
            method = "ms.channel.emit",
            @params = new { @event = "ed.installedApp.get", to = "host" },
        }, ct).ConfigureAwait(false);

        var msg = await wait.ConfigureAwait(false);
        var list = new List<TvApp>();
        // Dạng: {"event":"ed.installedApp.get","data":{"data":[{appId,name,app_type,icon,...}]}}
        if (msg.TryGetProperty("data", out var d) && d.TryGetProperty("data", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in arr.EnumerateArray())
            {
                var id = a.TryGetProperty("appId", out var v) ? v.GetString() : null;
                if (string.IsNullOrEmpty(id)) continue;
                list.Add(new TvApp
                {
                    AppId = id,
                    Name = a.TryGetProperty("name", out var n) ? n.GetString() ?? id : id,
                    AppType = a.TryGetProperty("app_type", out var t) && t.TryGetInt32(out var ti) ? ti : 2,
                    IconPath = a.TryGetProperty("icon", out var ic) ? ic.GetString() : null,
                });
            }
        }
        Capabilities.AppList = true;
        return list;
    }

    /// <summary>
    /// Mở app theo thứ tự WS (ed.apps.launch) → kiểm tra REST xem có chạy không → REST POST.
    /// TV không trả ack cho ed.apps.launch nên ta xác minh qua trạng thái app.
    /// </summary>
    public async Task<string> LaunchAppAsync(TvApp app, string? deepLinkMeta = null, CancellationToken ct = default)
    {
        if (Capabilities.LaunchWs != false && IsConnected)
        {
            await Remote.SendAsync(new
            {
                method = "ms.channel.emit",
                @params = new
                {
                    @event = "ed.apps.launch",
                    to = "host",
                    data = new
                    {
                        appId = app.AppId,
                        action_type = app.AppType == 4 ? "NATIVE_LAUNCH" : "DEEP_LINK",
                        metaTag = deepLinkMeta ?? "",
                    },
                },
            }, ct).ConfigureAwait(false);

            for (var i = 0; i < 6; i++)
            {
                await Task.Delay(500, ct).ConfigureAwait(false);
                var st = await GetAppStatusAsync(app.AppId, ct).ConfigureAwait(false);
                if (st is { Running: true })
                {
                    Capabilities.LaunchWs = true;
                    return "ws";
                }
                if (st is null && i >= 1) break; // REST không trả trạng thái → không xác minh được, thử REST launch
            }
            Log.Info($"ed.apps.launch không có hiệu lực cho {app.AppId}, chuyển sang REST");
        }

        if (await RestLaunchAsync(app.AppId, ct).ConfigureAwait(false))
        {
            Capabilities.LaunchRest = true;
            if (Capabilities.LaunchWs is null) Capabilities.LaunchWs = false;
            return "rest";
        }
        Capabilities.LaunchRest = false;
        throw new TvNotSupportedException("mở ứng dụng qua mạng LAN",
            "Model này chặn cả WebSocket và REST launch; hãy cấu hình SmartThings làm phương án dự phòng.");
    }

    public Task OpenBrowserAsync(string url, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https"))
            throw new ArgumentException("URL phải bắt đầu bằng http:// hoặc https://", nameof(url));
        return Remote.SendAsync(new
        {
            method = "ms.channel.emit",
            @params = new
            {
                @event = "ed.apps.launch",
                to = "host",
                data = new { appId = BrowserAppId, action_type = "NATIVE_LAUNCH", metaTag = u.ToString() },
            },
        }, ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (_remote is not null) await _remote.DisposeAsync().ConfigureAwait(false);
        _remote = null;
        if (_ownsHttp) _http.Dispose();
    }
}
