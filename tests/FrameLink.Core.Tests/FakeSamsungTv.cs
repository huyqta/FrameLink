using System.Collections.Concurrent;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace FrameLink.Core.Tests;

/// <summary>
/// TV Samsung The Frame giả lập, mô phỏng hành vi giao thức mà FrameLink dùng:
/// REST /api/v2, kênh samsung.remote.control, kênh com.samsung.art-app và socket tải ảnh.
/// Chạy HTTP/WS thường (không TLS) trên một cổng ngẫu nhiên.
/// </summary>
public sealed class FakeSamsungTv : IAsyncDisposable
{
    private WebApplication? _app;
    public int Port { get; private set; }

    public string IssuedToken { get; set; } = "12345678";
    /// <summary>true = TV từ chối (giống người dùng bấm Từ chối / token bị thu hồi).</summary>
    public bool Deny { get; set; }
    public bool WsLaunchWorks { get; set; } = true;
    public bool ArtSupported { get; set; } = true;
    public string PowerState { get; set; } = "on";

    public ConcurrentQueue<string> ReceivedKeys { get; } = new();
    public ConcurrentQueue<string> ReceivedText { get; } = new();
    public ConcurrentQueue<string?> TokensSeen { get; } = new();
    public ConcurrentDictionary<string, bool> Running { get; } = new();
    public ConcurrentDictionary<string, bool> Visible { get; } = new();
    public List<(string Id, string Name, int Type)> Apps { get; } = new()
    {
        ("3201907018807", "Netflix", 2), ("111299001912", "YouTube", 2), ("3201606009684", "Spotify", 2),
    };

    public string ArtMode { get; set; } = "off";
    public int Brightness { get; set; } = 5;
    public List<string> ArtContent { get; } = new() { "MY_F0001" };
    public string? SelectedArt { get; private set; }
    public byte[]? LastUpload { get; private set; }

    public async Task StartAsync()
    {
        var b = WebApplication.CreateSlimBuilder();
        b.Logging.ClearProviders();
        b.WebHost.UseUrls("http://127.0.0.1:0");
        _app = b.Build();
        _app.UseWebSockets();

        _app.MapGet("/api/v2/", () => Results.Content(DeviceJson(), "application/json"));
        _app.MapGet("/api/v2/applications/{id}", (string id) =>
            Apps.Any(a => a.Id == id)
                ? Results.Json(new { id, name = Apps.First(a => a.Id == id).Name, running = Running.ContainsKey(id), visible = Visible.ContainsKey(id), version = "1.0" })
                : Results.NotFound());
        _app.MapPost("/api/v2/applications/{id}", (string id) =>
        {
            Running[id] = true; Visible[id] = true;
            return Results.Ok(true);
        });
        _app.MapDelete("/api/v2/applications/{id}", (string id) =>
        {
            Running.TryRemove(id, out _); Visible.TryRemove(id, out _);
            return Results.Ok(true);
        });
        _app.Map("/api/v2/channels/{channel}", async (HttpContext ctx, string channel) =>
        {
            if (!ctx.WebSockets.IsWebSocketRequest) { ctx.Response.StatusCode = 400; return; }
            using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
            var token = ctx.Request.Query["token"].FirstOrDefault();
            TokensSeen.Enqueue(token);
            if (channel == "samsung.remote.control") await RemoteAsync(ws, token);
            else if (channel == "com.samsung.art-app") await ArtAsync(ws);
        });

        await _app.StartAsync();
        Port = new Uri(_app.Urls.First()).Port;
    }

    private string DeviceJson() => JsonSerializer.Serialize(new
    {
        device = new
        {
            FrameTVSupport = "true", TokenAuthSupport = "true", OS = "Tizen", PowerState,
            model = "22_PONTUSM_FTV", modelName = "QE55LS03BAUXXN", name = "[TV] Samsung Frame (55)",
            wifiMac = "64:1C:AE:11:22:33", ip = "127.0.0.1", firmwareVersion = "T-PTMFDEUC-1500.0", resolution = "3840x2160",
            developerMode = "0", id = "uuid:fake",
        },
        isSupport = "{\"remote_touchPad\":\"true\",\"remote_voiceControl\":\"true\"}",
        name = "[TV] Samsung Frame (55)", type = "Samsung SmartTV", version = "2.0.25",
    });

    private static Task SendAsync(WebSocket ws, object o) =>
        ws.SendAsync(Encoding.UTF8.GetBytes(o is string s ? s : JsonSerializer.Serialize(o)), WebSocketMessageType.Text, true, CancellationToken.None);

    private static async Task<JsonObject?> ReceiveAsync(WebSocket ws)
    {
        var buf = new byte[1 << 16];
        using var ms = new MemoryStream();
        WebSocketReceiveResult r;
        do
        {
            r = await ws.ReceiveAsync(buf, CancellationToken.None);
            if (r.MessageType == WebSocketMessageType.Close) return null;
            ms.Write(buf, 0, r.Count);
        } while (!r.EndOfMessage);
        return JsonNode.Parse(ms.ToArray()) as JsonObject;
    }

    private async Task RemoteAsync(WebSocket ws, string? token)
    {
        if (Deny)
        {
            await SendAsync(ws, new { @event = "ms.channel.unauthorized" });
            await ws.CloseAsync(WebSocketCloseStatus.PolicyViolation, "denied", CancellationToken.None);
            return;
        }
        await SendAsync(ws, new { @event = "ms.channel.connect", data = new { id = "c1", token = IssuedToken, clients = Array.Empty<object>() } });
        try
        {
            while (ws.State == WebSocketState.Open)
            {
                var msg = await ReceiveAsync(ws);
                if (msg is null) break;
                var method = msg["method"]?.ToString();
                var p = msg["params"] as JsonObject;
                if (method == "ms.remote.control")
                {
                    var type = p?["TypeOfRemote"]?.ToString();
                    if (type == "SendRemoteKey") ReceivedKeys.Enqueue($"{p!["Cmd"]}:{p["DataOfCmd"]}");
                    else if (type == "SendInputString") ReceivedText.Enqueue(Encoding.UTF8.GetString(Convert.FromBase64String(p!["Cmd"]!.ToString())));
                }
                else if (method == "ms.channel.emit")
                {
                    var evt = p?["event"]?.ToString();
                    if (evt == "ed.installedApp.get")
                    {
                        await SendAsync(ws, new
                        {
                            @event = "ed.installedApp.get",
                            from = "host",
                            data = new { data = Apps.Select(a => new { appId = a.Id, name = a.Name, app_type = a.Type, icon = $"/opt/{a.Id}.png", is_lock = 0 }) },
                        });
                    }
                    else if (evt == "ed.apps.launch" && WsLaunchWorks)
                    {
                        var id = p!["data"]!["appId"]!.ToString();
                        Running[id] = true; Visible[id] = true;
                    }
                }
            }
        }
        catch (WebSocketException) { }
    }

    private async Task ArtAsync(WebSocket ws)
    {
        await SendAsync(ws, new { @event = "ms.channel.connect", data = new { id = "a1" } });
        if (!ArtSupported) { await Task.Delay(10_000); return; } // firmware không trả ready/phản hồi
        await SendAsync(ws, new { @event = "ms.channel.ready", data = new { } });
        try
        {
            while (ws.State == WebSocketState.Open)
            {
                var msg = await ReceiveAsync(ws);
                if (msg is null) break;
                if (msg["params"]?["event"]?.ToString() != "art_app_request") continue;
                var req = JsonNode.Parse(msg["params"]!["data"]!.ToString())!.AsObject();
                var id = req["request_id"]?.ToString();
                async Task Reply(JsonObject inner)
                {
                    inner["request_id"] = id; inner["id"] = id; inner["target_client_id"] = "x";
                    await SendAsync(ws, new { @event = "d2d_service_message", data = inner.ToJsonString() });
                }
                switch (req["request"]?.ToString())
                {
                    case "get_api_version": await Reply(new JsonObject { ["event"] = "api_version", ["version"] = "4.3.4.0" }); break;
                    case "get_artmode_status": await Reply(new JsonObject { ["event"] = "artmode_status", ["value"] = ArtMode }); break;
                    case "set_artmode_status":
                        ArtMode = req["value"]!.ToString();
                        await Reply(new JsonObject { ["event"] = "art_mode_changed", ["status"] = ArtMode }); break;
                    case "get_brightness": await Reply(new JsonObject { ["event"] = "brightness", ["value"] = Brightness.ToString() }); break;
                    case "set_brightness":
                        Brightness = int.Parse(req["value"]!.ToString());
                        await Reply(new JsonObject { ["event"] = "brightness_changed", ["value"] = Brightness.ToString() }); break;
                    case "get_content_list":
                        var list = new JsonArray(ArtContent.Select(c => (JsonNode)new JsonObject { ["content_id"] = c, ["category_id"] = "MY-C0002", ["matte_id"] = "none", ["width"] = "3840", ["height"] = "2160" }).ToArray());
                        await Reply(new JsonObject { ["event"] = "content_list", ["content_list"] = list.ToJsonString() }); break;
                    case "select_image":
                        SelectedArt = req["content_id"]!.ToString();
                        await Reply(new JsonObject { ["event"] = "image_selected", ["content_id"] = SelectedArt }); break;
                    case "get_current_artwork":
                        await Reply(new JsonObject { ["event"] = "current_artwork", ["content_id"] = SelectedArt ?? ArtContent[0] }); break;
                    case "send_image":
                        await HandleUploadAsync(req, Reply); break;
                    default:
                        await Reply(new JsonObject { ["event"] = "error", ["error_code"] = "-1" }); break;
                }
            }
        }
        catch (WebSocketException) { }
    }

    private async Task HandleUploadAsync(JsonObject req, Func<JsonObject, Task> reply)
    {
        var size = int.Parse(req["file_size"]!.ToString());
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var accept = listener.AcceptTcpClientAsync();
        await reply(new JsonObject
        {
            ["event"] = "ready_to_use",
            ["conn_info"] = new JsonObject { ["ip"] = "127.0.0.1", ["port"] = port.ToString(), ["key"] = "k3y", ["secured"] = false }.ToJsonString(),
        });
        using var client = await accept;
        listener.Stop();
        var s = client.GetStream();
        var lenBuf = new byte[4];
        await s.ReadExactlyAsync(lenBuf);
        var header = new byte[BinaryPrimitives.ReadInt32BigEndian(lenBuf)];
        await s.ReadExactlyAsync(header);
        var h = JsonNode.Parse(header)!;
        if (h["secKey"]!.ToString() != "k3y" || int.Parse(h["fileLength"]!.ToString()) != size) throw new InvalidOperationException("bad header");
        var data = new byte[size];
        await s.ReadExactlyAsync(data);
        LastUpload = data;
        var cid = $"MY_F{ArtContent.Count + 1:0000}";
        ArtContent.Add(cid);
        await reply(new JsonObject { ["event"] = "image_added", ["content_id"] = cid });
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null) { await _app.StopAsync(); await _app.DisposeAsync(); }
    }
}
