using FrameLink.Core.Connectors;
using FrameLink.Core.Discovery;
using FrameLink.Core.Logging;
using FrameLink.Core.Models;
using FrameLink.Core.Protocol;
using FrameLink.Core.Security;
using FrameLink.Core.Storage;

namespace FrameLink.Core.Services;

/// <summary>Kết quả dò khả năng ở bước 4 của onboarding.</summary>
public sealed record CapabilityReport(TvDeviceInfo Info, TvCapabilities Capabilities, int AppCount, IReadOnlyList<string> Hints);

/// <summary>
/// Ghép đôi TV lần đầu: kết nối không token → TV hỏi "Cho phép FrameLink?" → nhận token,
/// lưu token vào ISecretStore, lưu vân tay chứng chỉ + hồ sơ TV vào SQLite, rồi dò khả năng.
/// </summary>
public sealed class PairingService(TvRepository tvs, AppRepository apps, ISecretStore secrets, TvSessionOptions? options = null)
{
    private readonly TvSessionOptions _opt = options ?? new TvSessionOptions();

    public Task<IReadOnlyList<DiscoveredTv>> DiscoverAsync(CancellationToken ct = default) =>
        SsdpDiscovery.DiscoverAsync(TimeSpan.FromSeconds(4), ct);

    public Task<TvDeviceInfo?> ProbeAsync(string ip, CancellationToken ct = default) =>
        SsdpDiscovery.ProbeAsync(ip, ct, _opt.RestPort);

    public async Task<(long DeviceId, CapabilityReport Report)> PairAsync(string ip, CancellationToken ct = default)
    {
        var ep = new TvEndpoint(ip, _opt.RestPort, _opt.WsPort, _opt.UseTls);
        await using var conn = new SamsungTvConnector(ep);
        var info = await conn.GetDeviceInfoAsync(ct).ConfigureAwait(false)
                   ?? throw new TvOfflineException();

        // Nếu TV đã ghép trước đó thì thử dùng lại token cũ để TV không hỏi lại.
        var existing = tvs.List().FirstOrDefault(t =>
            (info.WifiMac is not null && string.Equals(t.WifiMac, info.WifiMac, StringComparison.OrdinalIgnoreCase)) || t.Ip == ip);
        var tokenRef = existing?.TokenRef ?? $"framelink/tv/{DeviceRepository.NormalizeMac(info.WifiMac) ?? ip}";
        var oldToken = secrets.Get(tokenRef);

        Log.Info($"Ghép đôi với {info.ModelName} tại {ip}…");
        var token = await conn.ConnectAsync(oldToken, ct).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(token)) secrets.Set(tokenRef, token);

        var deviceId = tvs.Save(ip, info, tokenRef, conn.ObservedCertSha256);
        var report = await DetectCapabilitiesAsync(conn, deviceId, info, token, ct).ConfigureAwait(false);
        return (deviceId, report);
    }

    /// <summary>Checklist tự động: Remote ✓, Danh sách app ✓, Art Mode ✓/✗, Wake-on-LAN.</summary>
    public async Task<CapabilityReport> DetectCapabilitiesAsync(SamsungTvConnector conn, long deviceId, TvDeviceInfo info,
        string? token, CancellationToken ct = default)
    {
        var caps = new TvCapabilities { Remote = conn.IsConnected, TouchPad = info.TouchPadSupport };
        var hints = new List<string>();
        var appCount = 0;

        try
        {
            var list = await conn.GetInstalledAppsAsync(ct).ConfigureAwait(false);
            apps.Sync(deviceId, list);
            appCount = list.Count;
            caps.AppList = true;
        }
        catch (Exception ex) when (ex is TvException or TimeoutException)
        {
            hints.Add("Không lấy được danh sách app qua WebSocket; FrameLink sẽ dùng danh sách app phổ biến và REST.");
        }

        if (info.FrameTvSupport)
        {
            await using var art = new SamsungArtChannel(conn, token, conn.ObservedCertSha256);
            var ver = await art.ProbeAsync(ct).ConfigureAwait(false);
            caps.Art = ver is not null;
            caps.ArtApiVersion = ver;
            if (ver is null) hints.Add("Firmware này chưa mở Art Mode API; Art Studio chạy ở chế độ chỉ cục bộ. Hãy cập nhật firmware TV hoặc dùng SmartThings.");
        }
        else
        {
            hints.Add("TV không báo hỗ trợ The Frame (FrameTVSupport=false) nên Art Studio bị tắt.");
        }

        caps.WakeOnLan = !string.IsNullOrEmpty(info.WifiMac);
        hints.Add("Để bật TV từ PC: trên TV vào Cài đặt → Chung → Trình quản lý thiết bị ngoài → bật \"Bật bằng thiết bị di động\".");

        tvs.UpdateCapabilities(deviceId, caps);
        return new CapabilityReport(info, caps, appCount, hints);
    }
}
