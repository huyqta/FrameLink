using System.Text;
using FrameLink.Core;
using FrameLink.Core.Logging;
using FrameLink.Core.Models;
using FrameLink.Core.Protocol;
using FrameLink.Core.Services;

// framelink — điều khiển Samsung The Frame từ dòng lệnh. Dùng chung database với app FrameLink.
Console.OutputEncoding = Encoding.UTF8;
var argList = args.ToList();
Log.DebugEnabled = Take(argList, "--debug");
var tvOpt = TakeValue(argList, "--tv");
var dataDir = TakeValue(argList, "--data");

if (argList.Count == 0 || argList[0] is "-h" or "--help" or "help")
{
    PrintHelp();
    return 0;
}

await using var host = new FrameLinkHost(dataDir);
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
var ct = cts.Token;

try
{
    return argList[0] switch
    {
        "discover" => await Discover(),
        "pair" => await Pair(Arg(1, "IP của TV")),
        "devices" => Devices(),
        "lan" when Arg(1, "scan") == "scan" => await LanScan(),
        "tv" => await Tv(),
        _ => Unknown(),
    };
}
catch (TvException ex)
{
    Console.Error.WriteLine($"Lỗi: {ex.Message}");
    return 2;
}
catch (OperationCanceledException)
{
    return 130;
}

string Arg(int i, string name) =>
    i < argList.Count ? argList[i] : throw new TvException($"Thiếu tham số: {name}. Gõ 'framelink help'.");

int Unknown()
{
    Console.Error.WriteLine($"Lệnh không rõ: {string.Join(' ', argList)}");
    PrintHelp();
    return 1;
}

async Task<int> Discover()
{
    Console.WriteLine("Đang tìm Samsung TV trong mạng LAN (SSDP)…");
    var tvs = await host.Pairing.DiscoverAsync(ct);
    if (tvs.Count == 0) Console.WriteLine("Không thấy TV nào. Kiểm tra TV đang bật và cùng mạng, hoặc dùng: framelink pair <IP>");
    foreach (var t in tvs)
        Console.WriteLine($"  {t.Ip,-16} {t.Info.ModelName,-18} {t.Info.Name}  Frame={(t.Info.FrameTvSupport ? "có" : "không")}  Nguồn={t.Info.PowerState}");
    return 0;
}

async Task<int> Pair(string ip)
{
    Console.WriteLine($"Ghép đôi với {ip}… Hãy bấm \"Cho phép\" trên TV (30 giây).");
    var (id, r) = await host.Pairing.PairAsync(ip, ct);
    host.SelectTv(id);
    Console.WriteLine($"✓ Đã ghép: {r.Info.ModelName} ({r.Info.Name}), firmware {r.Info.FirmwareVersion}, năm model {r.Info.ModelYear}");
    Console.WriteLine($"  Remote:        {Mark(r.Capabilities.Remote)}");
    Console.WriteLine($"  Danh sách app: {Mark(r.Capabilities.AppList)} ({r.AppCount} app)");
    Console.WriteLine($"  Art Mode API:  {Mark(r.Capabilities.Art)} {r.Capabilities.ArtApiVersion}");
    Console.WriteLine($"  Touchpad:      {Mark(r.Capabilities.TouchPad)}");
    Console.WriteLine($"  Wake-on-LAN:   {Mark(r.Capabilities.WakeOnLan)}");
    foreach (var h in r.Hints) Console.WriteLine($"  ⓘ {h}");
    return 0;
}

int Devices()
{
    foreach (var d in host.Devices.List())
        Console.WriteLine($"  {(d.IsOnline ? "●" : "○")} {d.DisplayName,-28} {d.Kind,-11} {d.Ip,-16} {d.Mac,-18} {d.Vendor,-14} {d.Trust}");
    return 0;
}

async Task<int> LanScan()
{
    var ping = Take(argList, "--ping");
    Console.WriteLine(ping ? "Quét subnet hiện tại (ping) + bảng ARP…" : "Đọc bảng ARP + SSDP (thêm --ping để quét cả subnet)…");
    var r = await host.Lan.ScanAsync(ping, new Progress<int>(p => Console.Write($"\r  {p}%   ")), ct);
    Console.WriteLine();
    foreach (var d in r.Online.OrderBy(d => d.Ip))
        Console.WriteLine($"  {(r.NewDevices.Contains(d) ? "NEW" : "   ")} {d.Ip,-16} {d.Mac,-18} {d.Vendor ?? "?",-26} {d.DisplayName}");
    Console.WriteLine($"{r.Online.Count} online, {r.NewDevices.Count} mới, {r.WentOffline} vừa offline.");
    return 0;
}

async Task<int> Tv()
{
    var sub = Arg(1, "lệnh tv");
    if (sub == "list")
    {
        foreach (var t in host.Tvs.List())
            Console.WriteLine($"  {(t.DeviceId == host.CurrentTvId ? "*" : " ")} [{t.DeviceId}] {t.DisplayName} {t.ModelName} {t.Ip}");
        return 0;
    }
    if (sub == "select")
    {
        host.SelectTv(long.Parse(Arg(2, "id")));
        return 0;
    }

    var session = host.GetSession(tvOpt is null ? null : long.Parse(tvOpt))
                  ?? throw new TvException("Chưa có TV nào. Chạy 'framelink discover' rồi 'framelink pair <IP>'.");

    switch (sub)
    {
        case "info":
            await session.TryConnectAsync(ct);
            var i = session.LastInfo ?? await session.Connector.GetDeviceInfoAsync(ct);
            Console.WriteLine($"{session.Profile.DisplayName} · {session.Profile.ModelName} · {session.Profile.Ip}");
            Console.WriteLine($"Trạng thái: {session.State} · độ trễ {session.LatencyMs?.ToString() ?? "-"} ms · nguồn {i?.PowerState ?? "?"}");
            return 0;
        case "key":
            var key = Arg(2, "mã phím, ví dụ KEY_HOME").ToUpperInvariant();
            if (!key.StartsWith("KEY_")) key = "KEY_" + key;
            if (!SamsungKeys.IsValid(key)) throw new TvException($"Mã phím không hợp lệ: {key}");
            await session.RunAsync((c, t) => c.SendKeyAsync(key, t), ct);
            return 0;
        case "text":
            await session.RunAsync((c, t) => c.SendTextAsync(Arg(2, "văn bản"), t), ct);
            return 0;
        case "wake":
            await session.WakeAsync(ct);
            Console.WriteLine("Đã gửi Wake-on-LAN.");
            return 0;
        case "power":
            var mode = argList.Count > 2 ? argList[2] : "toggle";
            if (mode == "off")
            {
                Console.WriteLine("Giữ nút nguồn 4 giây để tắt hẳn TV…");
                await session.RunAsync((c, t) => c.HoldKeyAsync(SamsungKeys.Power, TimeSpan.FromSeconds(4), t), ct);
            }
            else await session.RunAsync((c, t) => c.SendKeyAsync(SamsungKeys.Power, t), ct);
            return 0;
        case "browser":
            await session.RunAsync((c, t) => c.OpenBrowserAsync(Arg(2, "URL"), t), ct);
            return 0;
        case "boost":
            var cold = Take(argList, "--cold");
            var res = await host.Boost.RunAsync(session, new BoostOptions { ColdReboot = cold },
                new Progress<BoostProgress>(p => Console.WriteLine($"  [{p.Percent,3}%] {p.Message}")), ct);
            Console.WriteLine($"Điểm sức khoẻ: {res.ScoreBefore} → {res.ScoreAfter}  ({HealthScore.Disclaimer})");
            return 0;
        case "app":
            return await App(session);
        case "art":
            return await Art(session);
        default:
            return Unknown();
    }
}

async Task<int> App(TvSession session)
{
    var op = Arg(2, "list|sync|launch|close|status|running");
    switch (op)
    {
        case "sync":
        case "list":
            var apps = op == "sync" || host.Apps.List(session.Profile.DeviceId).Count == 0
                ? await host.Catalog.SyncAsync(session, ct)
                : host.Apps.List(session.Profile.DeviceId);
            foreach (var a in apps)
                Console.WriteLine($"  {(a.IsFavorite ? "★" : " ")} {a.AppId,-22} {a.DisplayName}");
            return 0;
        case "launch":
            var via = await host.Catalog.LaunchAsync(session, Arg(3, "tên hoặc appId"), argList.Count > 4 ? argList[4] : null, ct);
            Console.WriteLine($"Đã mở (qua {via}).");
            return 0;
        case "close":
            var appId = host.Apps.Find(session.Profile.DeviceId, Arg(3, "tên hoặc appId"))?.AppId ?? argList[3];
            Console.WriteLine(await host.Catalog.CloseAsync(session, appId, ct) ? "Đã đóng." : "TV không đóng được app này.");
            return 0;
        case "status":
            var sid = host.Apps.Find(session.Profile.DeviceId, Arg(3, "tên hoặc appId"))?.AppId ?? argList[3];
            var st = await host.Catalog.StatusAsync(session, sid, ct);
            Console.WriteLine(st is null ? "Không rõ" : $"running={st.Running} visible={st.Visible}");
            return 0;
        case "running":
            foreach (var r in await host.Catalog.RunningAppsAsync(session, ct))
                Console.WriteLine($"  {(r.Visible ? "▶" : "·")} {r.AppId,-22} {r.Name}");
            return 0;
        case "fav":
            var fav = host.Apps.Find(session.Profile.DeviceId, Arg(3, "tên hoặc appId")) ?? throw new TvException("Không tìm thấy app.");
            host.Catalog.SetFavorite(session, fav.AppId, !fav.IsFavorite);
            return 0;
        default:
            return Unknown();
    }
}

async Task<int> Art(TvSession session)
{
    var op = Arg(2, "on|off|status|brightness|list|upload|show|slideshow");
    if (op == "import")
    {
        var item = await host.Art.ImportAsync(Arg(3, "đường dẫn ảnh"), ct: ct);
        Console.WriteLine($"Đã nhập #{item.Id}: {item.LocalPath}");
        return 0;
    }
    await session.RunAsync((_, _) => Task.CompletedTask, ct); // đảm bảo TV online (WoL nếu cần)
    await using var ch = host.Art.OpenChannel(session);
    switch (op)
    {
        case "on": await ch.SetArtModeAsync(true, ct); break;
        case "off": await ch.SetArtModeAsync(false, ct); break;
        case "status":
            Console.WriteLine($"Art Mode: {(await ch.GetArtModeAsync(ct) ? "bật" : "tắt")}, độ sáng {await ch.GetBrightnessAsync(ct)}, ảnh hiện tại {await ch.GetCurrentArtworkAsync(ct)}");
            break;
        case "brightness": await ch.SetBrightnessAsync(int.Parse(Arg(3, "1–10")), ct); break;
        case "list":
            foreach (var c in await ch.GetContentListAsync(ct: ct)) Console.WriteLine($"  {c.ContentId,-12} {c.Matte} {c.Width}x{c.Height}");
            break;
        case "upload":
            var item = await host.Art.ImportAsync(Arg(3, "đường dẫn ảnh"), ct: ct);
            Console.WriteLine($"Đang tải lên… content_id = {await host.Art.ShowOnTvAsync(session, item, true, ct)}");
            if (host.Art.StorageWarning(session)) Console.WriteLine("⚠ Đã có nhiều ảnh trên TV, cân nhắc xoá bớt ảnh cũ.");
            break;
        case "show": await ch.SelectImageAsync(Arg(3, "content_id"), true, ct); break;
        case "matte": await ch.ChangeMatteAsync(Arg(3, "content_id"), Arg(4, "matte_id, ví dụ modern_polar"), ct); break;
        case "slideshow":
            await ch.SetSlideshowAsync(int.Parse(Arg(3, "số phút, 0 = tắt")), Take(argList, "--shuffle"), ct: ct);
            break;
        default: return Unknown();
    }
    return 0;
}

static string Mark(bool b) => b ? "✓" : "✗";

static bool Take(List<string> a, string flag) => a.Remove(flag);

static string? TakeValue(List<string> a, string opt)
{
    var i = a.IndexOf(opt);
    if (i < 0 || i + 1 >= a.Count) return null;
    var v = a[i + 1];
    a.RemoveRange(i, 2);
    return v;
}

static void PrintHelp() => Console.WriteLine("""
    framelink — điều khiển Samsung The Frame qua mạng LAN

      framelink discover                      Tìm TV trong mạng (SSDP)
      framelink pair <IP>                     Ghép đôi (bấm Cho phép trên TV) + dò khả năng
      framelink tv list | select <id> | info
      framelink tv key <KEY_HOME|HOME|VOLUP…> Gửi phím
      framelink tv text "<văn bản>"           Gõ vào ô tìm kiếm đang mở trên TV
      framelink tv power [off]                Nhấn ngắn (Art Mode) / giữ 4s (tắt hẳn)
      framelink tv wake                       Wake-on-LAN
      framelink tv browser <url>              Mở URL trên trình duyệt TV
      framelink tv app list|sync|running      Danh sách app / app đang chạy
      framelink tv app launch <tên|appId> [metaTag]
      framelink tv app close|status|fav <tên|appId>
      framelink tv boost [--cold]             TV Boost (đóng app nền, tuỳ chọn khởi động lại sạch)
      framelink tv art on|off|status|list
      framelink tv art brightness <1-10>
      framelink tv art import|upload <ảnh>    Nhập (crop 16:9, 3840×2160) / nhập + đặt lên The Frame
      framelink tv art show <content_id> | matte <content_id> <matte> | slideshow <phút> [--shuffle]
      framelink lan scan [--ping]             Quét thiết bị LAN
      framelink devices                       Danh sách thiết bị đã biết

    Tuỳ chọn: --tv <id>  --data <thư mục dữ liệu>  --debug
    Dữ liệu: %LOCALAPPDATA%\FrameLink (dùng chung với app FrameLink)
    """);
