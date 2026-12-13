using System.Text.RegularExpressions;

namespace FrameLink.Core.Logging;

/// <summary>
/// Logger file đơn giản: logs/framelink-YYYYMMDD.log, giữ 7 ngày.
/// Mọi dòng đi qua Redact() để không lộ token / MAC đầy đủ (mục 8 tài liệu).
/// </summary>
public static partial class Log
{
    private static readonly object Gate = new();
    private static string? _dir;
    public static bool DebugEnabled { get; set; }
    public static event Action<string, string>? Written; // (level, message) cho UI / test

    public static void Init(string logDirectory, int keepDays = 7)
    {
        _dir = logDirectory;
        Directory.CreateDirectory(logDirectory);
        foreach (var f in Directory.EnumerateFiles(logDirectory, "framelink-*.log"))
        {
            if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-keepDays))
            {
                try { File.Delete(f); } catch { }
            }
        }
    }

    public static void Debug(string m) { if (DebugEnabled) Write("DBG", m); }
    public static void Info(string m) => Write("INF", m);
    public static void Warn(string m) => Write("WRN", m);
    public static void Error(string m, Exception? ex = null) => Write("ERR", ex is null ? m : $"{m}: {ex}");

    private static void Write(string level, string message)
    {
        message = Redact(message);
        Written?.Invoke(level, message);
        if (_dir is null) return;
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}{Environment.NewLine}";
        lock (Gate)
        {
            try { File.AppendAllText(Path.Combine(_dir, $"framelink-{DateTime.Now:yyyyMMdd}.log"), line); }
            catch { /* log không bao giờ được làm sập app */ }
        }
    }

    [GeneratedRegex(@"(token[""']?\s*[:=]\s*[""']?)([A-Za-z0-9\-_.]{4,})", RegexOptions.IgnoreCase)]
    private static partial Regex TokenRx();

    [GeneratedRegex(@"\b([0-9A-Fa-f]{2}[:-][0-9A-Fa-f]{2}[:-][0-9A-Fa-f]{2})[:-][0-9A-Fa-f]{2}[:-][0-9A-Fa-f]{2}[:-][0-9A-Fa-f]{2}\b")]
    private static partial Regex MacRx();

    /// <summary>Che token và 3 byte cuối của địa chỉ MAC.</summary>
    public static string Redact(string s)
    {
        s = TokenRx().Replace(s, m => m.Groups[1].Value + "***");
        s = MacRx().Replace(s, m => m.Groups[1].Value + ":xx:xx:xx");
        return s;
    }
}
