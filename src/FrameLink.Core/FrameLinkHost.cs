using FrameLink.Core.Devices;
using FrameLink.Core.Logging;
using FrameLink.Core.Models;
using FrameLink.Core.Security;
using FrameLink.Core.Services;
using FrameLink.Core.Storage;

namespace FrameLink.Core;

/// <summary>
/// Composition root của Lõi ứng dụng: database, repository, service và các phiên TV.
/// App WinUI, CLI và (sau này) app Android đều khởi tạo đúng một FrameLinkHost.
/// </summary>
public sealed class FrameLinkHost : IAsyncDisposable
{
    private readonly Dictionary<long, TvSession> _sessions = new();
    private readonly TvSessionOptions _sessionOptions;

    public string DataDirectory { get; }
    public Database Db { get; }
    public ISecretStore Secrets { get; }
    public DeviceRepository Devices { get; }
    public TvRepository Tvs { get; }
    public AppRepository Apps { get; }
    public SettingsRepository Settings { get; }
    public ArtRepository ArtRepo { get; }
    public MacroRepository Macros { get; }
    public AutomationRepository Automations { get; }

    public PairingService Pairing { get; }
    public AppCatalogService Catalog { get; }
    public TvBoostService Boost { get; }
    public ArtService Art { get; }
    public LanScanner Lan { get; }
    public AutomationEngine Automation { get; }
    public BackupService Backup { get; }

    public long? CurrentTvId { get; set; }
    public event Action<TvSession, TvConnectionState>? TvStateChanged;

    public FrameLinkHost(string? dataDirectory = null, ISecretStore? secrets = null, TvSessionOptions? sessionOptions = null)
    {
        DataDirectory = dataDirectory ?? Database.DefaultDataDirectory;
        Directory.CreateDirectory(DataDirectory);
        Log.Init(Path.Combine(DataDirectory, "logs"));
        Oui.LoadExtra(Path.Combine(DataDirectory, "oui.csv"));

        _sessionOptions = sessionOptions ?? new TvSessionOptions();
        Db = new Database(Path.Combine(DataDirectory, "framelink.db"));
        Db.Migrate();
        Secrets = secrets ?? new DpapiFileSecretStore(Path.Combine(DataDirectory, "secrets.bin"));

        Devices = new DeviceRepository(Db);
        Tvs = new TvRepository(Db, Devices);
        Apps = new AppRepository(Db);
        Settings = new SettingsRepository(Db);
        ArtRepo = new ArtRepository(Db);
        Macros = new MacroRepository(Db);
        Automations = new AutomationRepository(Db);

        Pairing = new PairingService(Tvs, Apps, Secrets, _sessionOptions);
        Catalog = new AppCatalogService(Apps, Devices);
        Boost = new TvBoostService(Catalog, Apps, Tvs, Devices);
        Art = new ArtService(ArtRepo, Secrets, Path.Combine(DataDirectory, "art"));
        Lan = new LanScanner(Devices);
        Backup = new BackupService(Db);
        Automation = new AutomationEngine(Automations, id => GetSession(id), Boost, Catalog, Art);

        Devices.PurgeEvents(Settings.GetInt("events_retention_days", 90));
        if (long.TryParse(Settings.Get("current_tv"), out var cur)) CurrentTvId = cur;
        CurrentTvId ??= Tvs.List().FirstOrDefault()?.DeviceId;
    }

    /// <summary>Phiên của TV (mặc định TV đang chọn). Tạo lười, dùng chung trong toàn app.</summary>
    public TvSession? GetSession(long? deviceId = null)
    {
        var id = deviceId ?? CurrentTvId;
        if (id is null) return null;
        lock (_sessions)
        {
            if (_sessions.TryGetValue(id.Value, out var s)) return s;
            var profile = Tvs.Get(id.Value);
            if (profile is null) return null;
            s = new TvSession(profile, Tvs, Secrets, _sessionOptions);
            s.StateChanged += (ss, st) => TvStateChanged?.Invoke(ss, st);
            _sessions[id.Value] = s;
            return s;
        }
    }

    public IReadOnlyList<TvSession> AllSessions() => Tvs.List().Select(t => GetSession(t.DeviceId)!).ToList();

    public void SelectTv(long deviceId)
    {
        CurrentTvId = deviceId;
        Settings.Set("current_tv", deviceId.ToString());
    }

    /// <summary>Sau khi ghép lại: bỏ phiên cũ để lần sau tạo phiên mới với token/cert mới.</summary>
    public async Task ResetSessionAsync(long deviceId)
    {
        TvSession? s;
        lock (_sessions) { _sessions.Remove(deviceId, out s); }
        if (s is not null) await s.DisposeAsync().ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        await Automation.DisposeAsync().ConfigureAwait(false);
        List<TvSession> all;
        lock (_sessions) { all = _sessions.Values.ToList(); _sessions.Clear(); }
        foreach (var s in all) await s.DisposeAsync().ConfigureAwait(false);
    }
}
