using System.Buffers.Binary;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FrameLink.Core.Logging;
using FrameLink.Core.Models;
using FrameLink.Core.Protocol;

namespace FrameLink.Core.Connectors;

/// <summary>
/// Kênh Art Mode của The Frame (com.samsung.art-app). Request đi trong "art_app_request",
/// phản hồi về trong "d2d_service_message" với data là CHUỖI JSON (JSON lồng JSON).
/// API này bị gỡ ở một số firmware 2022 và trở lại sau cập nhật 2024 → luôn dò trước bằng ProbeAsync().
/// </summary>
public sealed class SamsungArtChannel : IAsyncDisposable
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);
    private readonly SamsungTvConnector _owner;
    private readonly string? _token;
    private readonly string? _pinnedCert;
    private TvChannel? _ch;

    public SamsungArtChannel(SamsungTvConnector owner, string? token, string? pinnedCertSha256)
    {
        _owner = owner;
        _token = token;
        _pinnedCert = pinnedCertSha256;
    }

    public bool IsOpen => _ch?.IsOpen == true;

    public async Task OpenAsync(CancellationToken ct = default)
    {
        if (IsOpen) return;
        if (_ch is not null) await _ch.DisposeAsync().ConfigureAwait(false);
        var ch = new TvChannel();
        // TV gửi ms.channel.connect rồi ms.channel.ready; firmware cũ chỉ gửi connect.
        var ready = ch.Expect(m => TvChannel.IsEvent(m, "ms.channel.ready") || TvChannel.IsEvent(m, "ms.channel.unauthorized"),
            TimeSpan.FromSeconds(6), ct);
        var connected = ch.Expect(m => TvChannel.IsEvent(m, "ms.channel.connect"), TimeSpan.FromSeconds(6), ct);
        await ch.ConnectAsync(_owner.BuildChannelUri("com.samsung.art-app", _token), _pinnedCert, ct).ConfigureAwait(false);
        try
        {
            var first = await Task.WhenAny(ready, connected).ConfigureAwait(false);
            var msg = await first.ConfigureAwait(false);
            if (TvChannel.IsEvent(msg, "ms.channel.unauthorized")) throw new TvUnauthorizedException();
            if (first == connected)
            {
                // đợi thêm "ready" một chút, không bắt buộc
                try { await ready.WaitAsync(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false); } catch { }
            }
        }
        catch (TimeoutException)
        {
            await ch.DisposeAsync().ConfigureAwait(false);
            throw new TvNotSupportedException("Art Mode API", "Firmware không mở kênh com.samsung.art-app.");
        }
        _ = ready.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
        _ = connected.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
        _ch = ch;
    }

    /// <summary>Gửi một request Art và chờ phản hồi có cùng id (hoặc event mong đợi).</summary>
    public async Task<JsonObject> RequestAsync(string request, object? args = null, string? expectEvent = null,
        TimeSpan? timeout = null, CancellationToken ct = default)
    {
        await OpenAsync(ct).ConfigureAwait(false);
        var id = Guid.NewGuid().ToString();
        var data = args is null ? new JsonObject() : (JsonSerializer.SerializeToNode(args) as JsonObject ?? new JsonObject());
        data["request"] = request;
        data["id"] = id;
        data["request_id"] = id;

        var wait = _ch!.Expect(m => MatchD2d(m, id, expectEvent) is not null, timeout ?? DefaultTimeout, ct);
        await _ch.SendAsync(new
        {
            method = "ms.channel.emit",
            @params = new { @event = "art_app_request", to = "host", data = data.ToJsonString() },
        }, ct).ConfigureAwait(false);

        var msg = await wait.ConfigureAwait(false);
        var inner = MatchD2d(msg, id, expectEvent)!;
        if (inner["event"]?.GetValue<string>() == "error")
        {
            var code = inner["error_code"]?.ToString() ?? "?";
            throw new TvException($"TV trả lỗi Art API cho '{request}' (mã {code}).");
        }
        return inner;
    }

    /// <summary>Trả về object JSON bên trong nếu đây là d2d_service_message ứng với request.</summary>
    internal static JsonObject? MatchD2d(JsonElement msg, string id, string? expectEvent)
    {
        if (!TvChannel.IsEvent(msg, "d2d_service_message")) return null;
        if (!msg.TryGetProperty("data", out var d) || d.ValueKind != JsonValueKind.String) return null;
        JsonObject? inner;
        try { inner = JsonNode.Parse(d.GetString()!) as JsonObject; } catch (JsonException) { return null; }
        if (inner is null) return null;
        var rid = inner["request_id"]?.ToString() ?? inner["id"]?.ToString();
        if (rid == id) return inner;
        if (expectEvent is not null && inner["event"]?.ToString() == expectEvent && rid is null) return inner;
        return null;
    }

    // ───────────────────────── Các lệnh Art ─────────────────────────

    /// <summary>Dò xem TV có hỗ trợ Art API không. Trả về phiên bản API hoặc null.</summary>
    public async Task<string?> ProbeAsync(CancellationToken ct = default)
    {
        try
        {
            var r = await RequestAsync("get_api_version", timeout: TimeSpan.FromSeconds(5), ct: ct).ConfigureAwait(false);
            return r["version"]?.ToString() ?? "unknown";
        }
        catch (Exception ex) when (ex is TvException or TimeoutException)
        {
            Log.Info($"Art API không khả dụng: {ex.Message}");
            return null;
        }
    }

    public async Task<bool> GetArtModeAsync(CancellationToken ct = default)
    {
        var r = await RequestAsync("get_artmode_status", ct: ct).ConfigureAwait(false);
        return r["value"]?.ToString() == "on";
    }

    public Task SetArtModeAsync(bool on, CancellationToken ct = default) =>
        RequestAsync("set_artmode_status", new { value = on ? "on" : "off" }, ct: ct);

    public async Task<IReadOnlyList<TvArtContent>> GetContentListAsync(string? category = "MY-C0002", CancellationToken ct = default)
    {
        var r = await RequestAsync("get_content_list", new { category }, ct: ct).ConfigureAwait(false);
        var list = new List<TvArtContent>();
        var raw = r["content_list"];
        JsonArray? arr = raw switch
        {
            JsonArray a => a,
            JsonValue v when v.TryGetValue<string>(out var s) => JsonNode.Parse(s) as JsonArray,
            _ => null,
        };
        foreach (var n in arr ?? new JsonArray())
        {
            if (n is not JsonObject o) continue;
            list.Add(new TvArtContent(
                o["content_id"]?.ToString() ?? "",
                o["category_id"]?.ToString(),
                o["matte_id"]?.ToString(),
                int.TryParse(o["width"]?.ToString(), out var w) ? w : null,
                int.TryParse(o["height"]?.ToString(), out var h) ? h : null));
        }
        return list;
    }

    public async Task<string?> GetCurrentArtworkAsync(CancellationToken ct = default)
    {
        var r = await RequestAsync("get_current_artwork", ct: ct).ConfigureAwait(false);
        return r["content_id"]?.ToString();
    }

    public Task SelectImageAsync(string contentId, bool show = true, CancellationToken ct = default) =>
        RequestAsync("select_image", new { content_id = contentId, category_id = (string?)null, show }, ct: ct);

    public Task DeleteImagesAsync(IEnumerable<string> contentIds, CancellationToken ct = default) =>
        RequestAsync("delete_image_list", new { content_id_list = contentIds.Select(c => new { content_id = c }).ToArray() }, ct: ct);

    public async Task<int?> GetBrightnessAsync(CancellationToken ct = default)
    {
        var r = await RequestAsync("get_brightness", ct: ct).ConfigureAwait(false);
        return int.TryParse(r["value"]?.ToString(), out var v) ? v : null;
    }

    /// <summary>Độ sáng Art Mode, thang 1–10 (tuỳ firmware 0–50; giá trị bị kẹp ở UI).</summary>
    public Task SetBrightnessAsync(int value, CancellationToken ct = default) =>
        RequestAsync("set_brightness", new { value }, ct: ct);

    public async Task<IReadOnlyList<string>> GetMatteListAsync(CancellationToken ct = default)
    {
        var r = await RequestAsync("get_matte_list", ct: ct).ConfigureAwait(false);
        var result = new List<string>();
        var types = ParseArray(r["matte_type_list"]);
        var colors = ParseArray(r["matte_color_list"]);
        foreach (var t in types)
        foreach (var c in colors)
        {
            var tn = t?["matte_type"]?.ToString();
            var cn = c?["color"]?.ToString();
            if (tn is not null && cn is not null) result.Add($"{tn}_{cn}");
        }
        return result;
    }

    private static JsonArray ParseArray(JsonNode? n) => n switch
    {
        JsonArray a => a,
        JsonValue v when v.TryGetValue<string>(out var s) => JsonNode.Parse(s) as JsonArray ?? new JsonArray(),
        _ => new JsonArray(),
    };

    public Task ChangeMatteAsync(string contentId, string matteId, CancellationToken ct = default) =>
        RequestAsync("change_matte", new { content_id = contentId, matte_id = matteId }, ct: ct);

    /// <param name="minutes">0 = tắt slideshow.</param>
    public Task SetSlideshowAsync(int minutes, bool shuffle, string category = "MY-C0002", CancellationToken ct = default) =>
        RequestAsync("set_slideshow_status", new
        {
            value = minutes <= 0 ? "off" : minutes.ToString(),
            category_id = category,
            type = shuffle ? "shuffleslideshow" : "slideshow",
        }, ct: ct);

    /// <summary>
    /// Tải ảnh lên TV: gửi "send_image" → TV trả "ready_to_use" kèm ip/port/key của một socket phụ →
    /// mở TCP (TLS nếu secured), gửi [4 byte độ dài header][header JSON][bytes ảnh] → chờ "image_added".
    /// </summary>
    public async Task<string> UploadImageAsync(byte[] image, string fileType = "jpg", string matte = "none",
        CancellationToken ct = default)
    {
        var connId = Random.Shared.Next(0, int.MaxValue);
        var id = Guid.NewGuid().ToString();
        await OpenAsync(ct).ConfigureAwait(false);

        var data = new JsonObject
        {
            ["request"] = "send_image",
            ["file_type"] = fileType,
            ["request_id"] = id,
            ["id"] = id,
            ["conn_info"] = new JsonObject { ["d2d_mode"] = "socket", ["connection_id"] = connId, ["id"] = id },
            ["image_date"] = DateTime.Now.ToString("yyyy:MM:dd HH:mm:ss"),
            ["matte_id"] = matte,
            ["portrait_matte_id"] = matte,
            ["file_size"] = image.Length,
        };

        var readyWait = _ch!.Expect(m => MatchD2d(m, id, "ready_to_use")?["event"]?.ToString() == "ready_to_use",
            TimeSpan.FromSeconds(15), ct);
        var addedWait = _ch.Expect(m => MatchD2d(m, id, "image_added")?["event"]?.ToString() == "image_added",
            TimeSpan.FromSeconds(60), ct);
        await _ch.SendAsync(new
        {
            method = "ms.channel.emit",
            @params = new { @event = "art_app_request", to = "host", data = data.ToJsonString() },
        }, ct).ConfigureAwait(false);

        var ready = MatchD2d(await readyWait.ConfigureAwait(false), id, "ready_to_use")!;
        var connInfoNode = ready["conn_info"];
        var connInfo = connInfoNode is JsonValue cv && cv.TryGetValue<string>(out var cs)
            ? JsonNode.Parse(cs) as JsonObject
            : connInfoNode as JsonObject;
        if (connInfo is null) throw new TvException("TV không trả thông tin socket tải ảnh.");

        var ip = connInfo["ip"]?.ToString() ?? _owner.Endpoint.Host;
        var port = int.Parse(connInfo["port"]?.ToString() ?? "0");
        var key = connInfo["key"]?.ToString() ?? "";
        var secured = connInfo["secured"]?.ToString() is "true" or "True";

        // Chỉ chấp nhận socket trỏ về đúng TV (chống bị điều hướng sang máy khác).
        if (!string.Equals(ip, _owner.Endpoint.Host, StringComparison.OrdinalIgnoreCase))
            throw new TvException($"TV yêu cầu gửi ảnh tới địa chỉ lạ {ip}; đã huỷ.");

        using var tcp = new TcpClient();
        await tcp.ConnectAsync(ip, port, ct).ConfigureAwait(false);
        Stream stream = tcp.GetStream();
        if (secured)
        {
            var ssl = new SslStream(stream, false, (_, _, _, _) => true); // socket phụ dùng cert tự ký riêng
            await ssl.AuthenticateAsClientAsync(ip).ConfigureAwait(false);
            stream = ssl;
        }

        var header = JsonSerializer.SerializeToUtf8Bytes(new
        {
            num = 0,
            total = 1,
            fileLength = image.Length,
            fileName = "framelink",
            fileType,
            secKey = key,
            version = "0.0.1",
        });
        var len = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(len, header.Length);
        await stream.WriteAsync(len, ct).ConfigureAwait(false);
        await stream.WriteAsync(header, ct).ConfigureAwait(false);
        await stream.WriteAsync(image, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);

        var added = MatchD2d(await addedWait.ConfigureAwait(false), id, "image_added")!;
        await stream.DisposeAsync().ConfigureAwait(false);
        return added["content_id"]?.ToString() ?? throw new TvException("TV không trả content_id sau khi tải ảnh.");
    }

    public async ValueTask DisposeAsync()
    {
        if (_ch is not null) await _ch.DisposeAsync().ConfigureAwait(false);
        _ch = null;
    }
}
