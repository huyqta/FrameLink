using FrameLink.Core.Connectors;
using FrameLink.Core.Models;
using FrameLink.Core.Protocol;

namespace FrameLink.Core.Tests;

public class ProtocolTests
{
    [Fact]
    public async Task Pairing_saves_token_profile_and_capabilities()
    {
        await using var t = await TestHost.StartAsync();
        var (id, report) = await t.Host.Pairing.PairAsync("127.0.0.1");

        var tv = t.Host.Tvs.Get(id)!;
        Assert.Equal("QE55LS03BAUXXN", tv.ModelName);
        Assert.Equal("Samsung Frame (55)", tv.DisplayName);
        Assert.Equal("64:1C:AE:11:22:33", tv.WifiMac);
        // token nằm trong secret store, KHÔNG nằm trong SQLite
        Assert.Equal("12345678", t.Secrets.Get(tv.TokenRef!));
        Assert.DoesNotContain("12345678", ReadShared(t.Host.Db.Path + "-wal") + ReadShared(t.Host.Db.Path));

        Assert.True(report.Capabilities.Remote);
        Assert.True(report.Capabilities.AppList);
        Assert.True(report.Capabilities.Art);
        Assert.True(report.Capabilities.TouchPad);
        Assert.Equal(3, report.AppCount);
        Assert.Equal(2022, report.Info.ModelYear);
        Assert.Equal(3, t.Host.Apps.List(id).Count);
    }

    // Windows: SQLite đang giữ file để ghi → phải mở với FileShare.ReadWrite (File.ReadAllText chỉ cho FileShare.Read).
    private static string ReadShared(string path)
    {
        if (!File.Exists(path)) return "";
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var r = new StreamReader(fs, System.Text.Encoding.Latin1);
        return r.ReadToEnd();
    }

    [Fact]
    public async Task Reconnect_reuses_stored_token()
    {
        await using var t = await TestHost.StartAsync();
        await t.PairAsync();
        // lần ghép đầu: không token; các lần sau: token đã lưu
        Assert.Contains(t.Tv.TokensSeen, x => x == "12345678");
        Assert.Null(t.Tv.TokensSeen.First());
    }

    [Fact]
    public async Task Denied_pairing_throws_unauthorized()
    {
        await using var t = await TestHost.StartAsync();
        t.Tv.Deny = true;
        await Assert.ThrowsAsync<TvUnauthorizedException>(() => t.Host.Pairing.PairAsync("127.0.0.1"));
    }

    [Fact]
    public async Task Revoked_token_moves_session_to_unauthorized()
    {
        await using var t = await TestHost.StartAsync();
        var s = await t.PairAsync();
        await s.Connector.DisposeAsync();
        t.Tv.Deny = true;
        await t.Host.ResetSessionAsync(s.Profile.DeviceId);
        var s2 = t.Host.GetSession()!;
        Assert.False(await s2.TryConnectAsync(CancellationToken.None));
        Assert.Equal(TvConnectionState.Unauthorized, s2.State);
        await Assert.ThrowsAsync<TvUnauthorizedException>(() => s2.RunAsync((c, ct) => c.SendKeyAsync(SamsungKeys.Home, ct)));
    }

    [Fact]
    public async Task Keys_hold_and_text_are_sent_in_samsung_format()
    {
        await using var t = await TestHost.StartAsync();
        var s = await t.PairAsync();
        await s.RunAsync((c, ct) => c.SendKeyAsync(SamsungKeys.Home, ct));
        await s.RunAsync((c, ct) => c.HoldKeyAsync(SamsungKeys.Power, TimeSpan.FromMilliseconds(50), ct));
        await s.RunAsync((c, ct) => c.SendTextAsync("phim hành động", ct));

        await Eventually.TrueAsync(() => t.Tv.ReceivedKeys.Count >= 3 && !t.Tv.ReceivedText.IsEmpty);
        Assert.Equal(new[] { "Click:KEY_HOME", "Press:KEY_POWER", "Release:KEY_POWER" }, t.Tv.ReceivedKeys.ToArray());
        Assert.Equal("phim hành động", t.Tv.ReceivedText.Single());
    }

    [Fact]
    public async Task Launch_uses_websocket_when_it_works()
    {
        await using var t = await TestHost.StartAsync();
        var s = await t.PairAsync();
        var via = await t.Host.Catalog.LaunchAsync(s, "netflix");
        Assert.Equal("ws", via);
        Assert.True(t.Tv.Running.ContainsKey("3201907018807"));
        Assert.Equal(1, t.Host.Apps.Get(s.Profile.DeviceId, "3201907018807")!.LaunchCount);
    }

    [Fact]
    public async Task Launch_falls_back_to_rest_when_websocket_launch_is_blocked()
    {
        await using var t = await TestHost.StartAsync();
        t.Tv.WsLaunchWorks = false; // giống model mới chặn ed.apps.launch
        var s = await t.PairAsync();
        Assert.Equal("rest", await t.Host.Catalog.LaunchAsync(s, "YouTube"));
        // capability được học và lưu: lần sau đi thẳng REST
        Assert.False(t.Host.Tvs.Get(s.Profile.DeviceId)!.Capabilities.LaunchWs);
    }

    [Fact]
    public async Task Close_and_status_use_rest()
    {
        await using var t = await TestHost.StartAsync();
        var s = await t.PairAsync();
        t.Tv.Running["111299001912"] = true;
        Assert.True((await t.Host.Catalog.StatusAsync(s, "111299001912"))!.Running);
        Assert.True(await t.Host.Catalog.CloseAsync(s, "111299001912"));
        Assert.False((await t.Host.Catalog.StatusAsync(s, "111299001912"))!.Running);
    }

    [Fact]
    public void Channel_uri_encodes_name_and_token()
    {
        var c = new SamsungTvConnector(new TvEndpoint("192.168.1.20"));
        var u = c.BuildChannelUri("samsung.remote.control", "abc");
        Assert.Equal("wss://192.168.1.20:8002/api/v2/channels/samsung.remote.control?name=RnJhbWVMaW5r&token=abc", u.ToString());
    }
}
