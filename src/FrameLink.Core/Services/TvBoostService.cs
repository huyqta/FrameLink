using FrameLink.Core.Logging;
using FrameLink.Core.Models;
using FrameLink.Core.Protocol;
using FrameLink.Core.Storage;

namespace FrameLink.Core.Services;

public enum BoostStep { Scanning, Closing, ColdReboot, WaitingForTv, Done, Skipped }

public sealed record BoostProgress(BoostStep Step, string Message, int? Percent = null);

public sealed record BoostResult(int ScoreBefore, int ScoreAfter, IReadOnlyList<string> ClosedApps, bool ColdRebooted, string? SkippedReason);

public sealed class BoostOptions
{
    public bool ColdReboot { get; init; }
    /// <summary>Chạy theo lịch: bỏ qua nếu TV đang phát nội dung (có app đang hiển thị).</summary>
    public bool Scheduled { get; init; }
    public TimeSpan PowerHold { get; init; } = TimeSpan.FromSeconds(4);
    public TimeSpan OffWait { get; init; } = TimeSpan.FromSeconds(15);
    public TimeSpan BootWait { get; init; } = TimeSpan.FromSeconds(60);
}

/// <summary>
/// TV Boost (mục 5.3). Không có API xoá RAM, nên kết hợp: đóng app nền không nằm trong whitelist
/// + (tuỳ chọn) cold reboot = giữ KEY_POWER ~4s → chờ 15s → Wake-on-LAN.
/// </summary>
public sealed class TvBoostService(AppCatalogService catalog, AppRepository apps, TvRepository tvs, DeviceRepository devices)
{
    public async Task<BoostResult> RunAsync(TvSession session, BoostOptions options, IProgress<BoostProgress>? progress = null,
        CancellationToken ct = default)
    {
        progress?.Report(new BoostProgress(BoostStep.Scanning, "Đang quét app đang chạy…", 5));
        var running = await catalog.RunningAppsAsync(session, ct).ConfigureAwait(false);
        var before = HealthScore.Compute(session.LatencyMs, running.Count, session.Profile.LastColdReboot);

        if (options.Scheduled && running.Any(r => r.Visible))
        {
            const string reason = "TV đang phát nội dung, bỏ qua lần Boost theo lịch.";
            progress?.Report(new BoostProgress(BoostStep.Skipped, reason, 100));
            return new BoostResult(before, before, Array.Empty<string>(), false, reason);
        }

        var keep = apps.List(session.Profile.DeviceId).Where(a => a.KeepAlive).Select(a => a.AppId).ToHashSet();
        var toClose = running.Where(r => !keep.Contains(r.AppId)).ToList();
        var closed = new List<string>();
        for (var i = 0; i < toClose.Count; i++)
        {
            var r = toClose[i];
            progress?.Report(new BoostProgress(BoostStep.Closing, $"Đóng {r.Name ?? r.AppId} ({i + 1}/{toClose.Count})",
                10 + 40 * (i + 1) / Math.Max(1, toClose.Count)));
            if (await session.Connector.CloseAppAsync(r.AppId, ct).ConfigureAwait(false)) closed.Add(r.Name ?? r.AppId);
        }

        var rebooted = false;
        if (options.ColdReboot)
        {
            progress?.Report(new BoostProgress(BoostStep.ColdReboot, "Tắt hẳn TV (giữ nút nguồn)…", 55));
            await session.RunAsync((c, t) => c.HoldKeyAsync(SamsungKeys.Power, options.PowerHold, t), ct).ConfigureAwait(false);
            await Task.Delay(options.OffWait, ct).ConfigureAwait(false);

            progress?.Report(new BoostProgress(BoostStep.WaitingForTv, "Bật lại TV bằng Wake-on-LAN…", 70));
            if (!string.IsNullOrEmpty(session.Profile.WifiMac))
            {
                await session.WakeAsync(ct).ConfigureAwait(false);
                var deadline = DateTime.UtcNow + options.BootWait;
                while (DateTime.UtcNow < deadline)
                {
                    await Task.Delay(2000, ct).ConfigureAwait(false);
                    if (await session.TryConnectAsync(ct).ConfigureAwait(false)) break;
                }
            }
            else
            {
                Log.Warn("Không có MAC của TV nên không tự bật lại được sau cold reboot.");
            }
            var ts = Database.Now();
            tvs.SetColdReboot(session.Profile.DeviceId, ts);
            session.Profile.LastColdReboot = ts;
            rebooted = true;
        }

        var after = HealthScore.Compute(session.LatencyMs, running.Count - closed.Count, session.Profile.LastColdReboot);
        devices.AddEvent(session.Profile.DeviceId, "command", new { cmd = "tv.boost", closed, rebooted, before, after });
        progress?.Report(new BoostProgress(BoostStep.Done, $"Xong: đóng {closed.Count} app{(rebooted ? ", đã khởi động lại" : "")}.", 100));
        return new BoostResult(before, after, closed, rebooted, null);
    }
}

/// <summary>
/// Điểm sức khoẻ TV 0–100. ĐÂY LÀ ƯỚC LƯỢNG do FrameLink tự định nghĩa, KHÔNG phải số liệu RAM thật của TV.
/// Trừ điểm theo: độ trễ REST, số app chạy nền, số ngày từ lần cold reboot gần nhất.
/// </summary>
public static class HealthScore
{
    public const string Disclaimer = "Chỉ số ước lượng của FrameLink (độ trễ, app nền, thời gian từ lần khởi động lại), không phải RAM thật của TV.";

    public static int Compute(int? latencyMs, int backgroundApps, string? lastColdReboot, DateTime? nowUtc = null)
    {
        var now = nowUtc ?? DateTime.UtcNow;
        double score = 100;
        if (latencyMs is null) return 0;
        score -= Math.Clamp((latencyMs.Value - 30) / 6.0, 0, 30);       // 30ms → 0, 210ms+ → -30
        score -= Math.Clamp(backgroundApps * 8, 0, 40);                  // mỗi app nền -8, tối đa -40
        var days = DateTime.TryParse(lastColdReboot, null, System.Globalization.DateTimeStyles.AdjustToUniversal, out var t)
            ? (now - t).TotalDays
            : 14;                                                         // chưa từng → coi như 2 tuần
        score -= Math.Clamp(days * 2, 0, 30);                            // mỗi ngày -2, tối đa -30
        return (int)Math.Round(Math.Clamp(score, 0, 100));
    }
}
