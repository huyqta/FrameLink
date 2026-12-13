using FrameLink.Core.Models;
using FrameLink.Core.Services;
using FrameLink.Core.Storage;
using SkiaSharp;

namespace FrameLink.Core.Tests;

public class ServiceTests
{
    [Fact]
    public async Task Boost_closes_background_apps_except_whitelist()
    {
        await using var t = await TestHost.StartAsync();
        var s = await t.PairAsync();
        t.Tv.Running["3201907018807"] = true; // Netflix
        t.Tv.Running["111299001912"] = true;  // YouTube
        t.Tv.Running["3201606009684"] = true; // Spotify (giữ lại)
        t.Host.Catalog.SetKeepAlive(s, "3201606009684", true);

        var steps = new List<BoostStep>();
        var r = await t.Host.Boost.RunAsync(s, new BoostOptions(), new SyncProgress<BoostProgress>(p => steps.Add(p.Step)));

        Assert.Equal(2, r.ClosedApps.Count);
        Assert.True(t.Tv.Running.ContainsKey("3201606009684"));
        Assert.False(t.Tv.Running.ContainsKey("3201907018807"));
        Assert.True(r.ScoreAfter > r.ScoreBefore);
        Assert.Equal(BoostStep.Done, steps.Last());
    }

    [Fact]
    public async Task Scheduled_boost_skips_while_tv_is_playing()
    {
        await using var t = await TestHost.StartAsync();
        var s = await t.PairAsync();
        t.Tv.Running["3201907018807"] = true;
        t.Tv.Visible["3201907018807"] = true;
        var r = await t.Host.Boost.RunAsync(s, new BoostOptions { Scheduled = true });
        Assert.NotNull(r.SkippedReason);
        Assert.True(t.Tv.Running.ContainsKey("3201907018807"));
    }

    [Theory]
    [InlineData(20, 0, 0, 100)]
    [InlineData(null, 0, 0, 0)]
    [InlineData(30, 4, 1, 66)]
    [InlineData(400, 10, 30, 0)]
    public void Health_score(int? latency, int apps, int daysSinceReboot, int expected)
    {
        var now = new DateTime(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc);
        var last = now.AddDays(-daysSinceReboot).ToString("o");
        Assert.Equal(expected, HealthScore.Compute(latency, apps, last, now));
    }

    [Fact]
    public async Task Art_import_upload_and_select()
    {
        await using var t = await TestHost.StartAsync();
        var s = await t.PairAsync();

        // ảnh 4:3 dọc 1200×1600 → phải crop về 16:9 rồi resize 3840×2160
        var src = Path.Combine(t.Dir, "photo.png");
        using (var bmp = new SKBitmap(1200, 1600))
        {
            using (var c = new SKCanvas(bmp)) c.Clear(SKColors.CornflowerBlue);
            using var data = bmp.Encode(SKEncodedImageFormat.Png, 100);
            await File.WriteAllBytesAsync(src, data.ToArray());
        }
        var item = await t.Host.Art.ImportAsync(src);
        using (var outBmp = SKBitmap.Decode(item.LocalPath))
        {
            Assert.Equal(3840, outBmp.Width);
            Assert.Equal(2160, outBmp.Height);
        }
        // nhập trùng → cùng bản ghi
        Assert.Equal(item.Id, (await t.Host.Art.ImportAsync(src)).Id);

        var contentId = await t.Host.Art.ShowOnTvAsync(s, item);
        Assert.Equal("MY_F0002", contentId);
        Assert.Equal(contentId, t.Tv.SelectedArt);
        Assert.Equal(new FileInfo(item.LocalPath).Length, t.Tv.LastUpload!.Length);

        // lần thứ hai không tải lại
        Assert.Equal(contentId, await t.Host.Art.ShowOnTvAsync(s, item));
        Assert.Equal(2, t.Tv.ArtContent.Count);

        await using var ch = t.Host.Art.OpenChannel(s);
        await ch.SetArtModeAsync(true);
        Assert.True(await ch.GetArtModeAsync());
        await ch.SetBrightnessAsync(3);
        Assert.Equal(3, await ch.GetBrightnessAsync());
        Assert.Equal(2, (await ch.GetContentListAsync()).Count);
    }

    [Fact]
    public async Task Art_not_supported_is_detected()
    {
        await using var t = await TestHost.StartAsync();
        t.Tv.ArtSupported = false;
        var (_, report) = await t.Host.Pairing.PairAsync("127.0.0.1");
        Assert.False(report.Capabilities.Art);
        Assert.Contains(report.Hints, h => h.Contains("Art"));
    }

    [Fact]
    public void Center_crop_is_16x9()
    {
        Assert.Equal(new ArtService.PixelRect(0, 462, 1200, 675), ArtService.CenterCrop16x9(1200, 1600));
        Assert.Equal(new ArtService.PixelRect(160, 0, 1280, 720), ArtService.CenterCrop16x9(1600, 720));
    }

    [Fact]
    public void Art_schedule_supports_overnight_ranges()
    {
        var night = new ArtSchedule("22:00", "06:00");
        Assert.True(night.Contains(new TimeOnly(23, 0)));
        Assert.True(night.Contains(new TimeOnly(5, 59)));
        Assert.False(night.Contains(new TimeOnly(12, 0)));
    }

    [Fact]
    public async Task Daily_automation_fires_once_per_day()
    {
        await using var t = await TestHost.StartAsync();
        var s = await t.PairAsync();
        t.Tv.Running["111299001912"] = true;
        var id = t.Host.Automations.Save(new AutomationRecord
        {
            Name = "Boost 3h sáng", Enabled = true,
            Trigger = AutomationEngine.Json(new { type = "daily", at = "03:00" }),
            Actions = AutomationEngine.Json(new[] { new { type = "tv.boost" } }),
        });
        var engine = t.Host.Automation;
        engine.Clock = () => new DateTime(2026, 12, 13, 3, 1, 0);
        await engine.TickAsync();
        await engine.TickAsync();
        Assert.False(t.Tv.Running.ContainsKey("111299001912"));
        Assert.NotNull(t.Host.Automations.List().Single(a => a.Id == id).LastRun);

        engine.Clock = () => new DateTime(2026, 12, 13, 9, 0, 0);
        t.Tv.Running["111299001912"] = true;
        await engine.TickAsync();
        Assert.True(t.Tv.Running.ContainsKey("111299001912")); // ngoài cửa sổ giờ → không chạy
    }

    [Fact]
    public async Task Session_goes_offline_when_tv_disappears()
    {
        var t = await TestHost.StartAsync();
        try
        {
            var s = await t.PairAsync();
            await s.StartAsync();
            await t.Tv.DisposeAsync();
            await Eventually.TrueAsync(() => s.State is TvConnectionState.Offline, 8000);
            await Assert.ThrowsAsync<FrameLink.Core.Protocol.TvOfflineException>(() => s.RunAsync((c, ct) => c.SendKeyAsync("KEY_HOME", ct)));
        }
        finally
        {
            await t.Host.DisposeAsync();
        }
    }

    [Fact]
    public void Macro_rejects_invalid_keys()
    {
        Assert.Single(MacroPlayer.Parse("[{\"key\":\"KEY_HOME\",\"delayMs\":300}]"));
        Assert.Throws<ArgumentException>(() => MacroPlayer.Parse("[{\"key\":\"rm -rf\"}]"));
    }

    private sealed class SyncProgress<T>(Action<T> a) : IProgress<T> { public void Report(T v) => a(v); }
}

public class CropTests
{
    [Fact]
    public void Anchored_crop_moves_window()
    {
        Assert.Equal(new ArtService.PixelRect(0, 0, 1200, 675), ArtService.AnchoredCrop16x9(1200, 1600, CropAnchor.Top));
        Assert.Equal(new ArtService.PixelRect(0, 925, 1200, 675), ArtService.AnchoredCrop16x9(1200, 1600, CropAnchor.Bottom));
        Assert.Equal(new ArtService.PixelRect(320, 0, 1280, 720), ArtService.AnchoredCrop16x9(1600, 720, CropAnchor.Right));
    }
}
