using System.Text.Json;
using FrameLink.Core.Models;
using FrameLink.Core.Protocol;

namespace FrameLink.Core.Services;

/// <summary>Ghi / phát lại chuỗi phím kèm độ trễ (mục 5.5).</summary>
public sealed class MacroRecorder
{
    private readonly List<MacroStep> _steps = new();
    private DateTime _last = DateTime.UtcNow;
    public bool IsRecording { get; private set; }

    public void Start() { _steps.Clear(); _last = DateTime.UtcNow; IsRecording = true; }

    public void Record(string key)
    {
        if (!IsRecording) return;
        var now = DateTime.UtcNow;
        // độ trễ của bước TRƯỚC = khoảng thời gian tới phím này
        if (_steps.Count > 0) _steps[^1] = _steps[^1] with { DelayMs = (int)Math.Clamp((now - _last).TotalMilliseconds, 100, 10_000) };
        _steps.Add(new MacroStep(key));
        _last = now;
    }

    public string Stop() { IsRecording = false; return JsonSerializer.Serialize(_steps); }
}

public static class MacroPlayer
{
    public static IReadOnlyList<MacroStep> Parse(string json)
    {
        var steps = JsonSerializer.Deserialize<List<MacroStep>>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();
        foreach (var s in steps)
            if (!SamsungKeys.IsValid(s.Key)) throw new ArgumentException($"Phím không hợp lệ trong macro: {s.Key}");
        return steps;
    }

    public static async Task PlayAsync(TvSession session, Macro macro, CancellationToken ct = default)
    {
        var steps = Parse(macro.Steps);
        // Không cho phép macro chứa thao tác nguy hiểm (giữ nút nguồn lâu) – xem mục Rủi ro.
        await session.RunAsync(async (c, t) =>
        {
            foreach (var s in steps)
            {
                if (s.Hold) await c.HoldKeyAsync(s.Key, TimeSpan.FromMilliseconds(Math.Clamp(s.HoldMs, 100, 3000)), t).ConfigureAwait(false);
                else await c.SendKeyAsync(s.Key, t).ConfigureAwait(false);
                await Task.Delay(Math.Clamp(s.DelayMs, 50, 10_000), t).ConfigureAwait(false);
            }
        }, ct).ConfigureAwait(false);
    }
}

/// <summary>Scene "một cú bấm nhiều bước", ví dụ Xem phim = bật TV → đóng app nền → mở Netflix → âm lượng 18.</summary>
public sealed record SceneStep(string Type, string? Arg = null, int? Value = null);

public static class Scenes
{
    public static readonly IReadOnlyDictionary<string, SceneStep[]> Builtin = new Dictionary<string, SceneStep[]>
    {
        ["Xem phim"] = new[] { new SceneStep("wake"), new SceneStep("close_background"), new SceneStep("launch", "Netflix") },
        ["Nghe nhạc"] = new[] { new SceneStep("wake"), new SceneStep("launch", "Spotify") },
        ["Đi ngủ"] = new[] { new SceneStep("art_mode", Value: 1) },
    };

    public static async Task RunAsync(TvSession session, AppCatalogService catalog, IEnumerable<SceneStep> steps, CancellationToken ct = default)
    {
        foreach (var s in steps)
        {
            switch (s.Type)
            {
                case "wake":
                    await session.RunAsync((_, _) => Task.CompletedTask, ct).ConfigureAwait(false);
                    break;
                case "close_background":
                    foreach (var r in await catalog.RunningAppsAsync(session, ct).ConfigureAwait(false))
                        await session.Connector.CloseAppAsync(r.AppId, ct).ConfigureAwait(false);
                    break;
                case "launch" when s.Arg is not null:
                    await catalog.LaunchAsync(session, s.Arg, ct: ct).ConfigureAwait(false);
                    break;
                case "key" when s.Arg is not null:
                    await session.RunAsync((c, t) => c.SendKeyAsync(s.Arg, t), ct).ConfigureAwait(false);
                    break;
                case "art_mode":
                    // Trên The Frame, nhấn ngắn KEY_POWER khi đang xem TV = chuyển Art Mode
                    await session.RunAsync((c, t) => c.SendKeyAsync(SamsungKeys.Power, t), ct).ConfigureAwait(false);
                    break;
            }
            await Task.Delay(800, ct).ConfigureAwait(false);
        }
    }
}
