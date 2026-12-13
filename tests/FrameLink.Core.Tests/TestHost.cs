using FrameLink.Core.Security;
using FrameLink.Core.Services;

namespace FrameLink.Core.Tests;

/// <summary>FakeSamsungTv + FrameLinkHost với thư mục dữ liệu tạm và tuỳ chọn thời gian ngắn cho test.</summary>
public sealed class TestHost : IAsyncDisposable
{
    public FakeSamsungTv Tv { get; } = new();
    public FrameLinkHost Host { get; private set; } = null!;
    public InMemorySecretStore Secrets { get; } = new();
    public string Dir { get; } = Path.Combine(Path.GetTempPath(), "framelink-test-" + Guid.NewGuid().ToString("N")[..8]);

    public TvSessionOptions Options => new()
    {
        UseTls = false, RestPort = Tv.Port, WsPort = Tv.Port,
        PingInterval = TimeSpan.FromMilliseconds(200), FailuresBeforeReconnect = 2,
        Backoff = new[] { TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(200) },
        OfflineCommandWait = TimeSpan.FromSeconds(2),
    };

    public static async Task<TestHost> StartAsync()
    {
        var t = new TestHost();
        await t.Tv.StartAsync();
        t.Host = new FrameLinkHost(t.Dir, t.Secrets, t.Options);
        return t;
    }

    public async Task<TvSession> PairAsync()
    {
        var (id, _) = await Host.Pairing.PairAsync("127.0.0.1");
        Host.SelectTv(id);
        var s = Host.GetSession()!;
        Assert.True(await s.TryConnectAsync(CancellationToken.None));
        return s;
    }

    public async ValueTask DisposeAsync()
    {
        await Host.DisposeAsync();
        await Tv.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(Dir, true); } catch { }
    }
}

public static class Eventually
{
    public static async Task TrueAsync(Func<bool> cond, int timeoutMs = 3000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < until)
        {
            if (cond()) return;
            await Task.Delay(25);
        }
        Assert.True(cond(), "Điều kiện không thành sau thời gian chờ");
    }
}
