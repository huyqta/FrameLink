using System.Text.Json;
using System.Text.Json.Nodes;
using FrameLink.Core.Logging;
using FrameLink.Core.Protocol;
using FrameLink.Core.Storage;

namespace FrameLink.Core.Services;

/// <summary>
/// Quy tắc "Khi … thì …" (mục 5.5). Trigger JSON:
///   {"type":"daily","at":"03:00"} · {"type":"interval","minutes":30}
///   {"type":"pc_lock"} · {"type":"pc_unlock"} · {"type":"bt_away","address":"AA:BB:..","minutes":10}
/// Action JSON (mảng):
///   {"type":"tv.boost","coldReboot":false} · {"type":"tv.art_mode"} · {"type":"tv.power_off"}
///   {"type":"tv.wake"} · {"type":"app.launch","app":"Netflix"} · {"type":"art.rotate"} · {"type":"key","key":"KEY_HOME"}
/// </summary>
public sealed class AutomationEngine : IAsyncDisposable
{
    private readonly AutomationRepository _repo;
    private readonly Func<long?, TvSession?> _sessionFor;
    private readonly TvBoostService _boost;
    private readonly AppCatalogService _catalog;
    private readonly ArtService? _art;
    private readonly CancellationTokenSource _cts = new();
    private readonly Dictionary<long, DateTime> _lastFired = new();
    private readonly Dictionary<string, DateTime> _btLastSeen = new(StringComparer.OrdinalIgnoreCase);
    private Task? _loop;

    public Func<DateTime> Clock { get; set; } = () => DateTime.Now;
    public event Action<string, string>? RuleExecuted; // (tên, trạng thái)

    public AutomationEngine(AutomationRepository repo, Func<long?, TvSession?> sessionFor, TvBoostService boost,
        AppCatalogService catalog, ArtService? art)
    {
        _repo = repo; _sessionFor = sessionFor; _boost = boost; _catalog = catalog; _art = art;
    }

    public void Start() => _loop ??= Task.Run(LoopAsync);

    private async Task LoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try { await TickAsync(_cts.Token).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException) { Log.Warn($"Automation tick: {ex.Message}"); }
            try { await Task.Delay(TimeSpan.FromSeconds(30), _cts.Token).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>Kiểm tra các trigger theo thời gian. Public để test.</summary>
    public async Task TickAsync(CancellationToken ct = default)
    {
        var now = Clock();
        foreach (var rule in _repo.List().Where(r => r.Enabled))
        {
            var trig = JsonNode.Parse(rule.Trigger) as JsonObject;
            var type = trig?["type"]?.ToString();
            var due = type switch
            {
                "daily" => IsDailyDue(rule.Id, trig!["at"]?.ToString(), now),
                "interval" => IsIntervalDue(rule.Id, int.TryParse(trig!["minutes"]?.ToString(), out var m) ? m : 60, now),
                "bt_away" => IsBtAwayDue(rule.Id, trig!["address"]?.ToString(), int.TryParse(trig["minutes"]?.ToString(), out var bm) ? bm : 10, now),
                _ => false,
            };
            if (due) await ExecuteAsync(rule, ct).ConfigureAwait(false);
        }
    }

    private bool IsDailyDue(long id, string? at, DateTime now)
    {
        if (!TimeOnly.TryParse(at, out var t)) return false;
        var todayAt = now.Date + t.ToTimeSpan();
        if (now < todayAt || now > todayAt.AddMinutes(5)) return false; // cửa sổ 5 phút
        if (_lastFired.TryGetValue(id, out var last) && last.Date == now.Date) return false;
        _lastFired[id] = now;
        return true;
    }

    private bool IsIntervalDue(long id, int minutes, DateTime now)
    {
        if (_lastFired.TryGetValue(id, out var last) && now - last < TimeSpan.FromMinutes(minutes)) return false;
        _lastFired[id] = now;
        return true;
    }

    /// <summary>Gọi khi BLE thấy một thiết bị (điện thoại của bạn).</summary>
    public void ReportBluetoothSeen(string address) { lock (_btLastSeen) _btLastSeen[address] = Clock(); }

    private bool IsBtAwayDue(long id, string? address, int minutes, DateTime now)
    {
        if (address is null) return false;
        DateTime seen;
        lock (_btLastSeen) if (!_btLastSeen.TryGetValue(address, out seen)) return false; // chưa từng thấy → không kích hoạt
        if (now - seen < TimeSpan.FromMinutes(minutes)) return false;
        if (_lastFired.TryGetValue(id, out var last) && last > seen) return false; // đã chạy cho lần rời đi này
        _lastFired[id] = now;
        return true;
    }

    /// <summary>Gọi từ app Windows khi có sự kiện hệ thống (pc_lock, pc_unlock).</summary>
    public async Task RaiseAsync(string eventType, CancellationToken ct = default)
    {
        foreach (var rule in _repo.List().Where(r => r.Enabled))
        {
            var type = (JsonNode.Parse(rule.Trigger) as JsonObject)?["type"]?.ToString();
            if (type == eventType) await ExecuteAsync(rule, ct).ConfigureAwait(false);
        }
    }

    public async Task ExecuteAsync(AutomationRecord rule, CancellationToken ct = default)
    {
        var detail = new List<string>();
        var status = "ok";
        try
        {
            var actions = JsonNode.Parse(rule.Actions) as JsonArray ?? new JsonArray();
            foreach (var a in actions.OfType<JsonObject>())
            {
                long? dev = long.TryParse(a["deviceId"]?.ToString(), out var d) ? d : null;
                var s = _sessionFor(dev) ?? throw new TvException("Chưa có TV nào được ghép đôi.");
                switch (a["type"]?.ToString())
                {
                    case "tv.boost":
                        var r = await _boost.RunAsync(s, new BoostOptions { Scheduled = true, ColdReboot = a["coldReboot"]?.GetValue<bool>() == true }, null, ct).ConfigureAwait(false);
                        detail.Add(r.SkippedReason ?? $"boost: đóng {r.ClosedApps.Count} app");
                        break;
                    case "tv.wake":
                        await s.WakeAsync(ct).ConfigureAwait(false);
                        detail.Add("wake");
                        break;
                    case "tv.art_mode":
                        await s.RunAsync((c, t) => c.SendKeyAsync(SamsungKeys.Power, t), ct).ConfigureAwait(false);
                        detail.Add("art mode");
                        break;
                    case "tv.power_off":
                        await s.RunAsync((c, t) => c.HoldKeyAsync(SamsungKeys.Power, TimeSpan.FromSeconds(4), t), ct).ConfigureAwait(false);
                        detail.Add("power off");
                        break;
                    case "app.launch":
                        await _catalog.LaunchAsync(s, a["app"]?.ToString() ?? "", ct: ct).ConfigureAwait(false);
                        detail.Add($"launch {a["app"]}");
                        break;
                    case "key":
                        var key = a["key"]?.ToString() ?? "";
                        if (!SamsungKeys.IsValid(key)) throw new ArgumentException($"Phím không hợp lệ: {key}");
                        await s.RunAsync((c, t) => c.SendKeyAsync(key, t), ct).ConfigureAwait(false);
                        detail.Add(key);
                        break;
                    case "art.rotate" when _art is not null:
                        var item = await _art.RotateAsync(s, TimeOnly.FromDateTime(Clock()), ct).ConfigureAwait(false);
                        detail.Add(item is null ? "art: không có bộ sưu tập theo giờ" : $"art: {Path.GetFileName(item.LocalPath)}");
                        break;
                    default:
                        detail.Add($"bỏ qua action không rõ: {a["type"]}");
                        break;
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            status = "error";
            detail.Add(ex.Message);
        }
        var text = string.Join("; ", detail);
        _repo.RecordRun(rule.Id, status, text);
        RuleExecuted?.Invoke(rule.Name, $"{status}: {text}");
        Log.Info($"Rule '{rule.Name}' → {status}: {text}");
    }

    public static string Json(object o) => JsonSerializer.Serialize(o);

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        if (_loop is not null) { try { await _loop.ConfigureAwait(false); } catch { } }
        _cts.Dispose();
    }
}
