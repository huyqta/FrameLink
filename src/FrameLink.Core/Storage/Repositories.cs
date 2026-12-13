using System.Text.Json;
using Dapper;
using FrameLink.Core.Models;

namespace FrameLink.Core.Storage;

public sealed class DeviceRepository(Database db)
{
    /// <summary>Ghi nhận một thiết bị vừa thấy. Trả về (thiết bị, có phải mới lần đầu không).</summary>
    public (Device Device, bool IsNew) Upsert(DiscoveredDevice d)
    {
        using var c = db.Open();
        var now = Database.Now();
        var mac = NormalizeMac(d.Mac);
        Device? existing = mac is not null
            ? c.QuerySingleOrDefault<Device>("SELECT * FROM devices WHERE kind=@k AND mac=@m", new { k = d.Kind, m = mac })
            : c.QuerySingleOrDefault<Device>("SELECT * FROM devices WHERE kind=@k AND mac IS NULL AND ip=@ip", new { k = d.Kind, ip = d.Ip });

        if (existing is null)
        {
            var id = c.ExecuteScalar<long>(@"
                INSERT INTO devices (kind, display_name, mac, ip, vendor, rssi, battery_pct, first_seen, last_seen, is_online)
                VALUES (@Kind, @Name, @Mac, @Ip, @Vendor, @Rssi, @BatteryPct, @now, @now, 1);
                SELECT last_insert_rowid();",
                new { d.Kind, Name = d.Name ?? d.Ip ?? mac ?? "Thiết bị", Mac = mac, d.Ip, d.Vendor, d.Rssi, d.BatteryPct, now });
            AddEvent(c, id, "new_device", new { d.Ip, d.Vendor });
            return (c.QuerySingle<Device>("SELECT * FROM devices WHERE id=@id", new { id }), true);
        }

        var wasOffline = !existing.IsOnline;
        c.Execute(@"
            UPDATE devices SET ip=COALESCE(@Ip, ip), vendor=COALESCE(vendor, @Vendor), rssi=COALESCE(@Rssi, rssi),
                   battery_pct=COALESCE(@BatteryPct, battery_pct), last_seen=@now, is_online=1,
                   display_name=CASE WHEN display_name IN (ip, mac) AND @Name IS NOT NULL THEN @Name ELSE display_name END
            WHERE id=@Id",
            new { existing.Id, d.Ip, d.Vendor, d.Rssi, d.BatteryPct, d.Name, now });
        if (wasOffline) AddEvent(c, existing.Id, "online", null);
        return (c.QuerySingle<Device>("SELECT * FROM devices WHERE id=@Id", new { existing.Id }), false);
    }

    /// <summary>Đánh dấu offline mọi thiết bị thuộc các loại cho trước không được thấy kể từ mốc thời gian.</summary>
    public int MarkMissingOffline(IEnumerable<string> kinds, string seenSince)
    {
        using var c = db.Open();
        var ids = c.Query<long>("SELECT id FROM devices WHERE kind IN @kinds AND is_online=1 AND last_seen < @seenSince",
            new { kinds, seenSince }).ToList();
        foreach (var id in ids)
        {
            c.Execute("UPDATE devices SET is_online=0 WHERE id=@id", new { id });
            AddEvent(c, id, "offline", null);
        }
        return ids.Count;
    }

    /// <summary>Đặt trạng thái online của một thiết bị; ghi sự kiện online/offline khi thay đổi.</summary>
    public void SetOnline(long id, bool online)
    {
        using var c = db.Open();
        var changed = c.Execute("UPDATE devices SET is_online=@v, last_seen=CASE WHEN @v=1 THEN @now ELSE last_seen END WHERE id=@id AND is_online<>@v",
            new { id, v = online ? 1 : 0, now = Database.Now() });
        if (changed > 0) AddEvent(c, id, online ? "online" : "offline", null);
    }

    public IReadOnlyList<Device> List(string? kind = null, bool? online = null, string? trust = null, string? search = null)
    {
        using var c = db.Open();
        var sql = "SELECT * FROM devices WHERE 1=1";
        if (kind is not null) sql += " AND kind=@kind";
        if (online is not null) sql += " AND is_online=@online";
        if (trust is not null) sql += " AND trust=@trust";
        if (!string.IsNullOrWhiteSpace(search)) sql += " AND (display_name LIKE @q OR ip LIKE @q OR mac LIKE @q OR vendor LIKE @q)";
        sql += " ORDER BY is_online DESC, last_seen DESC";
        return c.Query<Device>(sql, new { kind, online = online is null ? (int?)null : online.Value ? 1 : 0, trust, q = $"%{search}%" }).ToList();
    }

    public Device? Get(long id)
    {
        using var c = db.Open();
        return c.QuerySingleOrDefault<Device>("SELECT * FROM devices WHERE id=@id", new { id });
    }

    public void Update(long id, string? displayName = null, string? trust = null, string? tags = null, string? notes = null, string? icon = null)
    {
        using var c = db.Open();
        c.Execute(@"UPDATE devices SET display_name=COALESCE(@displayName, display_name), trust=COALESCE(@trust, trust),
                    tags=COALESCE(@tags, tags), notes=COALESCE(@notes, notes), icon=COALESCE(@icon, icon) WHERE id=@id",
            new { id, displayName, trust, tags, notes, icon });
    }

    /// <summary>Gộp thiết bị trùng (do MAC ngẫu nhiên): chuyển lịch sử sang thiết bị giữ lại rồi xoá bản kia.</summary>
    public void Merge(long keepId, long removeId)
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        c.Execute("UPDATE device_events SET device_id=@keepId WHERE device_id=@removeId", new { keepId, removeId }, tx);
        c.Execute("DELETE FROM devices WHERE id=@removeId", new { removeId }, tx);
        tx.Commit();
    }

    public void Delete(long id)
    {
        using var c = db.Open();
        c.Execute("DELETE FROM devices WHERE id=@id", new { id });
    }

    public void AddEvent(long deviceId, string type, object? payload)
    {
        using var c = db.Open();
        AddEvent(c, deviceId, type, payload);
    }

    private static void AddEvent(System.Data.IDbConnection c, long deviceId, string type, object? payload) =>
        c.Execute("INSERT INTO device_events (device_id, ts, type, payload) VALUES (@deviceId, @ts, @type, @payload)",
            new { deviceId, ts = Database.Now(), type, payload = payload is null ? null : JsonSerializer.Serialize(payload) });

    public IReadOnlyList<DeviceEvent> Events(long? deviceId, string since, int limit = 500)
    {
        using var c = db.Open();
        return c.Query<DeviceEvent>(
            "SELECT * FROM device_events WHERE (@deviceId IS NULL OR device_id=@deviceId) AND ts >= @since ORDER BY ts DESC LIMIT @limit",
            new { deviceId, since, limit }).ToList();
    }

    public int PurgeEvents(int retentionDays)
    {
        using var c = db.Open();
        return c.Execute("DELETE FROM device_events WHERE ts < @cut",
            new { cut = DateTime.UtcNow.AddDays(-retentionDays).ToString("yyyy-MM-ddTHH:mm:ss.fffZ") });
    }

    public static string? NormalizeMac(string? mac)
    {
        if (string.IsNullOrWhiteSpace(mac)) return null;
        var hex = new string(mac.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
        if (hex.Length != 12) return mac.ToUpperInvariant();
        return string.Join(':', Enumerable.Range(0, 6).Select(i => hex.Substring(i * 2, 2)));
    }
}

public sealed class DeviceEvent
{
    public long Id { get; set; }
    public long DeviceId { get; set; }
    public string Ts { get; set; } = "";
    public string Type { get; set; } = "";
    public string? Payload { get; set; }
}

public sealed class TvRepository(Database db, DeviceRepository devices)
{
    /// <summary>Lưu/cập nhật một TV sau khi ghép đôi. Trả về device_id.</summary>
    public long Save(string ip, TvDeviceInfo info, string? tokenRef, string? certSha256)
    {
        var (dev, _) = devices.Upsert(new DiscoveredDevice(DeviceKind.SamsungTv, info.WifiMac, ip,
            CleanName(info.Name) ?? info.ModelName ?? "Samsung TV", "Samsung"));
        using var c = db.Open();
        c.Execute(@"
            INSERT INTO tv_profiles (device_id, model_name, firmware, wifi_mac, token_ref, cert_sha256, capabilities)
            VALUES (@id, @ModelName, @FirmwareVersion, @WifiMac, @tokenRef, @certSha256, '{}')
            ON CONFLICT(device_id) DO UPDATE SET model_name=excluded.model_name, firmware=excluded.firmware,
                wifi_mac=COALESCE(excluded.wifi_mac, wifi_mac), token_ref=COALESCE(excluded.token_ref, token_ref),
                cert_sha256=COALESCE(cert_sha256, excluded.cert_sha256)",
            new { id = dev.Id, info.ModelName, info.FirmwareVersion, info.WifiMac, tokenRef, certSha256 });
        return dev.Id;
    }

    /// <summary>"[TV] Samsung Frame (55)" → "Samsung Frame (55)".</summary>
    public static string? CleanName(string? name) =>
        name is null ? null : System.Text.RegularExpressions.Regex.Replace(name, @"^\[TV\]\s*", "").Trim();

    private const string SelectSql = @"
        SELECT d.id AS DeviceId, d.display_name AS DisplayName, d.ip AS Ip, p.model_name AS ModelName, p.firmware AS Firmware,
               p.wifi_mac AS WifiMac, p.token_ref AS TokenRef, p.cert_sha256 AS CertSha256, p.capabilities AS CapabilitiesJson,
               p.smartthings_id AS SmartThingsId, p.last_cold_reboot AS LastColdReboot
        FROM devices d JOIN tv_profiles p ON p.device_id = d.id";

    private sealed class Row
    {
        public long DeviceId { get; set; }
        public string DisplayName { get; set; } = "";
        public string? Ip { get; set; }
        public string? ModelName { get; set; }
        public string? Firmware { get; set; }
        public string? WifiMac { get; set; }
        public string? TokenRef { get; set; }
        public string? CertSha256 { get; set; }
        public string? CapabilitiesJson { get; set; }
        public string? SmartThingsId { get; set; }
        public string? LastColdReboot { get; set; }

        public TvProfile ToProfile() => new()
        {
            DeviceId = DeviceId, DisplayName = DisplayName, Ip = Ip ?? "", ModelName = ModelName, Firmware = Firmware,
            WifiMac = WifiMac, TokenRef = TokenRef, CertSha256 = CertSha256, SmartThingsId = SmartThingsId,
            LastColdReboot = LastColdReboot,
            Capabilities = string.IsNullOrEmpty(CapabilitiesJson) ? new() :
                JsonSerializer.Deserialize<TvCapabilities>(CapabilitiesJson) ?? new(),
        };
    }

    public IReadOnlyList<TvProfile> List()
    {
        using var c = db.Open();
        return c.Query<Row>(SelectSql + " ORDER BY d.display_name").Select(r => r.ToProfile()).ToList();
    }

    public TvProfile? Get(long deviceId)
    {
        using var c = db.Open();
        return c.QuerySingleOrDefault<Row>(SelectSql + " WHERE d.id=@deviceId", new { deviceId })?.ToProfile();
    }

    public void UpdateCapabilities(long deviceId, TvCapabilities caps)
    {
        using var c = db.Open();
        c.Execute("UPDATE tv_profiles SET capabilities=@json WHERE device_id=@deviceId",
            new { deviceId, json = JsonSerializer.Serialize(caps) });
    }

    public void UpdateIp(long deviceId, string ip)
    {
        using var c = db.Open();
        c.Execute("UPDATE devices SET ip=@ip WHERE id=@deviceId", new { deviceId, ip });
    }

    public void SetColdReboot(long deviceId, string ts)
    {
        using var c = db.Open();
        c.Execute("UPDATE tv_profiles SET last_cold_reboot=@ts WHERE device_id=@deviceId", new { deviceId, ts });
    }

    public void ClearCertificate(long deviceId)
    {
        using var c = db.Open();
        c.Execute("UPDATE tv_profiles SET cert_sha256=NULL WHERE device_id=@deviceId", new { deviceId });
    }
}

public sealed class AppRepository(Database db)
{
    /// <summary>Đồng bộ danh sách app từ TV; giữ nguyên các thuộc tính cục bộ (yêu thích, ẩn, alias…).</summary>
    public void Sync(long deviceId, IEnumerable<TvApp> apps)
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        foreach (var a in apps)
        {
            c.Execute(@"INSERT INTO tv_apps (device_id, app_id, name, icon_path) VALUES (@deviceId, @AppId, @Name, @IconPath)
                        ON CONFLICT(device_id, app_id) DO UPDATE SET name=excluded.name, icon_path=COALESCE(excluded.icon_path, icon_path)",
                new { deviceId, a.AppId, a.Name, a.IconPath }, tx);
        }
        tx.Commit();
    }

    public IReadOnlyList<TvApp> List(long deviceId, bool includeHidden = true)
    {
        using var c = db.Open();
        return c.Query<TvApp>(@"SELECT * FROM tv_apps WHERE device_id=@deviceId AND (@includeHidden=1 OR is_hidden=0)
                                ORDER BY is_favorite DESC, COALESCE(sort_order, 1e9), name",
            new { deviceId, includeHidden = includeHidden ? 1 : 0 }).ToList();
    }

    public TvApp? Get(long deviceId, string appId)
    {
        using var c = db.Open();
        return c.QuerySingleOrDefault<TvApp>("SELECT * FROM tv_apps WHERE device_id=@deviceId AND app_id=@appId", new { deviceId, appId });
    }

    /// <summary>Tìm app theo id hoặc tên (không phân biệt hoa thường), dùng cho CLI: "app launch netflix".</summary>
    public TvApp? Find(long deviceId, string query)
    {
        var all = List(deviceId);
        return all.FirstOrDefault(a => a.AppId.Equals(query, StringComparison.OrdinalIgnoreCase))
               ?? all.FirstOrDefault(a => a.DisplayName.Equals(query, StringComparison.OrdinalIgnoreCase))
               ?? all.FirstOrDefault(a => a.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    public void SetFlags(long deviceId, string appId, bool? favorite = null, bool? hidden = null, bool? keepAlive = null, string? alias = null)
    {
        using var c = db.Open();
        c.Execute(@"UPDATE tv_apps SET is_favorite=COALESCE(@favorite, is_favorite), is_hidden=COALESCE(@hidden, is_hidden),
                    keep_alive=COALESCE(@keepAlive, keep_alive), alias=COALESCE(@alias, alias)
                    WHERE device_id=@deviceId AND app_id=@appId",
            new { deviceId, appId, favorite = B(favorite), hidden = B(hidden), keepAlive = B(keepAlive), alias });
    }

    private static int? B(bool? b) => b is null ? null : b.Value ? 1 : 0;

    public void RecordLaunch(long deviceId, string appId)
    {
        using var c = db.Open();
        c.Execute("UPDATE tv_apps SET launch_count=launch_count+1, last_launched=@ts WHERE device_id=@deviceId AND app_id=@appId",
            new { deviceId, appId, ts = Database.Now() });
    }

    public IReadOnlyList<(long Id, string Name)> Groups()
    {
        using var c = db.Open();
        return c.Query<(long, string)>("SELECT id, name FROM app_groups ORDER BY sort_order, name").ToList();
    }

    public long AddGroup(string name)
    {
        using var c = db.Open();
        return c.ExecuteScalar<long>("INSERT INTO app_groups (name, sort_order) VALUES (@name, (SELECT COALESCE(MAX(sort_order),0)+1 FROM app_groups)); SELECT last_insert_rowid();", new { name });
    }

    public void AddToGroup(long groupId, long deviceId, string appId)
    {
        using var c = db.Open();
        c.Execute("INSERT OR IGNORE INTO app_group_items (group_id, device_id, app_id, sort_order) VALUES (@groupId, @deviceId, @appId, 0)",
            new { groupId, deviceId, appId });
    }

    public void RemoveFromGroup(long groupId, long deviceId, string appId)
    {
        using var c = db.Open();
        c.Execute("DELETE FROM app_group_items WHERE group_id=@groupId AND device_id=@deviceId AND app_id=@appId", new { groupId, deviceId, appId });
    }

    public IReadOnlyList<string> AppIdsInGroup(long groupId, long deviceId)
    {
        using var c = db.Open();
        return c.Query<string>("SELECT app_id FROM app_group_items WHERE group_id=@groupId AND device_id=@deviceId ORDER BY sort_order",
            new { groupId, deviceId }).ToList();
    }
}

public sealed class SettingsRepository(Database db)
{
    public string? Get(string key)
    {
        using var c = db.Open();
        return c.QuerySingleOrDefault<string>("SELECT value FROM settings WHERE key=@key", new { key });
    }

    public string Get(string key, string fallback) => Get(key) ?? fallback;
    public bool GetBool(string key, bool fallback = false) => bool.TryParse(Get(key), out var b) ? b : fallback;
    public int GetInt(string key, int fallback) => int.TryParse(Get(key), out var i) ? i : fallback;

    public void Set(string key, string value)
    {
        using var c = db.Open();
        c.Execute("INSERT INTO settings (key, value) VALUES (@key, @value) ON CONFLICT(key) DO UPDATE SET value=excluded.value", new { key, value });
    }

    public IReadOnlyDictionary<string, string> All()
    {
        using var c = db.Open();
        return c.Query<(string Key, string Value)>("SELECT key, value FROM settings").ToDictionary(r => r.Key, r => r.Value);
    }
}

public sealed class ArtRepository(Database db)
{
    public ArtItem? FindBySha(string sha)
    {
        using var c = db.Open();
        return c.QuerySingleOrDefault<ArtItem>("SELECT * FROM art_items WHERE sha256=@sha", new { sha });
    }

    public long Add(ArtItem item)
    {
        using var c = db.Open();
        return c.ExecuteScalar<long>(@"INSERT INTO art_items (local_path, sha256, width, height, crop_rect, matte, added_at)
                                       VALUES (@LocalPath, @Sha256, @Width, @Height, @CropRect, @Matte, @AddedAt); SELECT last_insert_rowid();", item);
    }

    public IReadOnlyList<ArtItem> List()
    {
        using var c = db.Open();
        return c.Query<ArtItem>("SELECT * FROM art_items ORDER BY added_at DESC").ToList();
    }

    public void Delete(long id)
    {
        using var c = db.Open();
        c.Execute("DELETE FROM art_items WHERE id=@id", new { id });
    }

    public void MarkOnTv(long artId, long deviceId, string contentId)
    {
        using var c = db.Open();
        c.Execute(@"INSERT INTO art_on_tv (art_id, device_id, content_id, uploaded_at) VALUES (@artId, @deviceId, @contentId, @ts)
                    ON CONFLICT(art_id, device_id) DO UPDATE SET content_id=excluded.content_id, uploaded_at=excluded.uploaded_at",
            new { artId, deviceId, contentId, ts = Database.Now() });
    }

    public string? ContentIdOnTv(long artId, long deviceId)
    {
        using var c = db.Open();
        return c.QuerySingleOrDefault<string>("SELECT content_id FROM art_on_tv WHERE art_id=@artId AND device_id=@deviceId", new { artId, deviceId });
    }

    public int CountOnTv(long deviceId)
    {
        using var c = db.Open();
        return c.ExecuteScalar<int>("SELECT COUNT(*) FROM art_on_tv WHERE device_id=@deviceId", new { deviceId });
    }

    public void RemoveFromTv(long deviceId, string contentId)
    {
        using var c = db.Open();
        c.Execute("DELETE FROM art_on_tv WHERE device_id=@deviceId AND content_id=@contentId", new { deviceId, contentId });
    }

    public IReadOnlyList<ArtCollection> Collections()
    {
        using var c = db.Open();
        return c.Query<ArtCollection>("SELECT * FROM art_collections ORDER BY name").ToList();
    }

    public long AddCollection(string name, string? scheduleJson)
    {
        using var c = db.Open();
        return c.ExecuteScalar<long>("INSERT INTO art_collections (name, schedule) VALUES (@name, @scheduleJson); SELECT last_insert_rowid();", new { name, scheduleJson });
    }

    public void AddToCollection(long collectionId, long artId)
    {
        using var c = db.Open();
        c.Execute("INSERT OR IGNORE INTO art_collection_items (collection_id, art_id, sort_order) VALUES (@collectionId, @artId, (SELECT COALESCE(MAX(sort_order),0)+1 FROM art_collection_items WHERE collection_id=@collectionId))",
            new { collectionId, artId });
    }

    public IReadOnlyList<ArtItem> ItemsInCollection(long collectionId)
    {
        using var c = db.Open();
        return c.Query<ArtItem>(@"SELECT a.* FROM art_items a JOIN art_collection_items i ON i.art_id=a.id
                                  WHERE i.collection_id=@collectionId ORDER BY i.sort_order", new { collectionId }).ToList();
    }
}

public sealed class MacroRepository(Database db)
{
    public IReadOnlyList<Macro> List()
    {
        using var c = db.Open();
        return c.Query<Macro>("SELECT * FROM macros ORDER BY name").ToList();
    }

    public long Save(Macro m)
    {
        using var c = db.Open();
        if (m.Id == 0)
            return c.ExecuteScalar<long>("INSERT INTO macros (name, steps, hotkey) VALUES (@Name, @Steps, @Hotkey); SELECT last_insert_rowid();", m);
        c.Execute("UPDATE macros SET name=@Name, steps=@Steps, hotkey=@Hotkey WHERE id=@Id", m);
        return m.Id;
    }

    public void Delete(long id)
    {
        using var c = db.Open();
        c.Execute("DELETE FROM macros WHERE id=@id", new { id });
    }
}

public sealed class AutomationRecord
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public bool Enabled { get; set; }
    public string Trigger { get; set; } = "{}";
    public string Actions { get; set; } = "[]";
    public string? LastRun { get; set; }
}

public sealed class AutomationRun
{
    public long Id { get; set; }
    public long AutomationId { get; set; }
    public string AutomationName { get; set; } = "";
    public string StartedAt { get; set; } = "";
    public string Status { get; set; } = "";
    public string? Detail { get; set; }
}

public sealed class AutomationRepository(Database db)
{
    public IReadOnlyList<AutomationRecord> List()
    {
        using var c = db.Open();
        return c.Query<AutomationRecord>("SELECT * FROM automations ORDER BY name").ToList();
    }

    public long Save(AutomationRecord a)
    {
        using var c = db.Open();
        if (a.Id == 0)
            return c.ExecuteScalar<long>("INSERT INTO automations (name, enabled, trigger, actions) VALUES (@Name, @Enabled, @Trigger, @Actions); SELECT last_insert_rowid();", a);
        c.Execute("UPDATE automations SET name=@Name, enabled=@Enabled, trigger=@Trigger, actions=@Actions WHERE id=@Id", a);
        return a.Id;
    }

    public void Delete(long id)
    {
        using var c = db.Open();
        c.Execute("DELETE FROM automations WHERE id=@id", new { id });
    }

    public IReadOnlyList<AutomationRun> Runs(int limit = 50)
    {
        using var c = db.Open();
        return c.Query<AutomationRun>(@"SELECT r.id, r.automation_id, a.name AS automation_name, r.started_at, r.status, r.detail
                                        FROM automation_runs r JOIN automations a ON a.id = r.automation_id
                                        ORDER BY r.started_at DESC LIMIT @limit", new { limit }).ToList();
    }

    public void RecordRun(long automationId, string status, string? detail)
    {
        using var c = db.Open();
        var ts = Database.Now();
        c.Execute("INSERT INTO automation_runs (automation_id, started_at, status, detail) VALUES (@automationId, @ts, @status, @detail); UPDATE automations SET last_run=@ts WHERE id=@automationId",
            new { automationId, ts, status, detail });
    }
}
