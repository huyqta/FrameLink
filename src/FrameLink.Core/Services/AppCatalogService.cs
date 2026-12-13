using FrameLink.Core.Models;
using FrameLink.Core.Protocol;
using FrameLink.Core.Storage;

namespace FrameLink.Core.Services;

/// <summary>Quản lý danh sách app (mục 5.2): đồng bộ, mở/đóng, trạng thái, yêu thích, nhóm, Scenes.</summary>
public sealed class AppCatalogService(AppRepository apps, DeviceRepository devices)
{
    /// <summary>App phổ biến dùng khi TV không trả ed.installedApp.get (model mới chặn).</summary>
    public static readonly IReadOnlyList<TvApp> WellKnownApps = new[]
    {
        new TvApp { AppId = "3201907018807", Name = "Netflix", AppType = 2 },
        new TvApp { AppId = "111299001912", Name = "YouTube", AppType = 2 },
        new TvApp { AppId = "3201606009684", Name = "Spotify", AppType = 2 },
        new TvApp { AppId = "3201512006785", Name = "Prime Video", AppType = 2 },
        new TvApp { AppId = "3201901017640", Name = "Disney+", AppType = 2 },
        new TvApp { AppId = "3202110025305", Name = "FPT Play", AppType = 2 },
        new TvApp { AppId = "org.tizen.browser", Name = "Internet", AppType = 4 },
    };

    public async Task<IReadOnlyList<TvApp>> SyncAsync(TvSession session, CancellationToken ct = default)
    {
        IReadOnlyList<TvApp> list;
        try
        {
            list = await session.RunAsync((c, t) => c.GetInstalledAppsAsync(t), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or TvException and not TvOfflineException and not TvUnauthorizedException)
        {
            list = WellKnownApps;
        }
        apps.Sync(session.Profile.DeviceId, list);
        session.PersistCapabilities();
        return apps.List(session.Profile.DeviceId);
    }

    public IReadOnlyList<TvApp> List(TvSession session, bool includeHidden = false) =>
        apps.List(session.Profile.DeviceId, includeHidden);

    public async Task<string> LaunchAsync(TvSession session, string appIdOrName, string? deepLinkMeta = null, CancellationToken ct = default)
    {
        var app = apps.Find(session.Profile.DeviceId, appIdOrName)
                  ?? WellKnownApps.FirstOrDefault(a => a.Name.Equals(appIdOrName, StringComparison.OrdinalIgnoreCase) || a.AppId == appIdOrName)
                  ?? new TvApp { AppId = appIdOrName, Name = appIdOrName, AppType = 2 };
        var via = await session.RunAsync((c, t) => c.LaunchAppAsync(app, deepLinkMeta, t), ct).ConfigureAwait(false);
        apps.RecordLaunch(session.Profile.DeviceId, app.AppId);
        devices.AddEvent(session.Profile.DeviceId, "command", new { cmd = "app.launch", app = app.AppId, via });
        session.PersistCapabilities();
        return via;
    }

    public async Task<bool> CloseAsync(TvSession session, string appId, CancellationToken ct = default)
    {
        var ok = await session.RunAsync((c, t) => c.CloseAppAsync(appId, t), ct).ConfigureAwait(false);
        devices.AddEvent(session.Profile.DeviceId, "command", new { cmd = "app.close", app = appId, ok });
        return ok;
    }

    public Task<TvAppStatus?> StatusAsync(TvSession session, string appId, CancellationToken ct = default) =>
        session.RunAsync((c, t) => c.GetAppStatusAsync(appId, t), ct);

    /// <summary>Hỏi trạng thái từng app (không có endpoint liệt kê app đang chạy), song song tối đa 4.</summary>
    public async Task<IReadOnlyList<TvAppStatus>> RunningAppsAsync(TvSession session, CancellationToken ct = default)
    {
        var all = apps.List(session.Profile.DeviceId);
        var result = new List<TvAppStatus>();
        await Parallel.ForEachAsync(all, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (a, t) =>
        {
            var st = await session.Connector.GetAppStatusAsync(a.AppId, t).ConfigureAwait(false);
            if (st is { Running: true }) lock (result) result.Add(st with { Name = st.Name ?? a.DisplayName });
        }).ConfigureAwait(false);
        return result;
    }

    public void SetFavorite(TvSession s, string appId, bool v) => apps.SetFlags(s.Profile.DeviceId, appId, favorite: v);
    public void SetHidden(TvSession s, string appId, bool v) => apps.SetFlags(s.Profile.DeviceId, appId, hidden: v);
    public void SetKeepAlive(TvSession s, string appId, bool v) => apps.SetFlags(s.Profile.DeviceId, appId, keepAlive: v);
    public void Rename(TvSession s, string appId, string alias) => apps.SetFlags(s.Profile.DeviceId, appId, alias: alias);
}
