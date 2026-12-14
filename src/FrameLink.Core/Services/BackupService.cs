using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;
using FrameLink.Core.Storage;

namespace FrameLink.Core.Services;

/// <summary>
/// Xuất/Nhập JSON để sao lưu hoặc chuyển máy (mục 7). Không chứa token: token nằm trong
/// Credential Locker của máy cũ, nên sau khi khôi phục cần ghép đôi lại TV (TV sẽ hỏi Cho phép một lần).
/// Không xuất lịch sử sự kiện (device_events, automation_runs).
/// </summary>
public sealed class BackupService(Database db)
{
    /// <summary>Thứ tự theo khoá ngoại: bảng cha trước.</summary>
    private static readonly string[] Tables =
    {
        "devices", "tv_profiles", "tv_apps", "app_groups", "app_group_items", "art_items", "art_on_tv",
        "art_collections", "art_collection_items", "macros", "automations", "settings",
    };

    public string Export()
    {
        using var c = db.Open();
        var root = new JsonObject
        {
            ["format"] = "framelink-backup",
            ["schema"] = c.ExecuteScalar<int>("PRAGMA user_version;"),
            ["exported_at"] = Database.Now(),
        };
        foreach (var t in Tables)
        {
            var rows = new JsonArray();
            foreach (IDictionary<string, object?> row in c.Query($"SELECT * FROM {t}"))
            {
                var o = new JsonObject();
                foreach (var (k, v) in row) o[k] = ToNode(v);
                rows.Add(o);
            }
            root[t] = rows;
        }
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>Thay toàn bộ dữ liệu cấu hình bằng nội dung bản sao lưu (trong một transaction).</summary>
    public int Import(string json)
    {
        var root = JsonNode.Parse(json) as JsonObject ?? throw new InvalidDataException("File sao lưu không hợp lệ.");
        if (root["format"]?.ToString() != "framelink-backup") throw new InvalidDataException("Không phải file sao lưu FrameLink.");
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        foreach (var t in Enumerable.Reverse(Tables)) c.Execute($"DELETE FROM {t}", transaction: tx);
        var count = 0;
        foreach (var t in Tables)
        {
            if (root[t] is not JsonArray rows) continue;
            var columns = c.Query<string>($"SELECT name FROM pragma_table_info('{t}')", transaction: tx).ToHashSet();
            foreach (var row in rows.OfType<JsonObject>())
            {
                var cols = row.Select(kv => kv.Key).Where(columns.Contains).ToList(); // bỏ cột lạ (schema khác)
                if (cols.Count == 0) continue;
                var p = new DynamicParameters();
                foreach (var col in cols) p.Add(col, ToClr(row[col]));
                c.Execute($"INSERT INTO {t} ({string.Join(',', cols)}) VALUES ({string.Join(',', cols.Select(x => "@" + x))})", p, tx);
                count++;
            }
        }
        tx.Commit();
        return count;
    }

    private static JsonNode? ToNode(object? v) => v switch
    {
        null => null,
        long l => JsonValue.Create(l),
        int i => JsonValue.Create(i),
        double d => JsonValue.Create(d),
        byte[] b => JsonValue.Create(Convert.ToBase64String(b)),
        _ => JsonValue.Create(v.ToString()),
    };

    private static object? ToClr(JsonNode? n) => n switch
    {
        null => null,
        JsonValue v when v.TryGetValue<long>(out var l) => l,
        JsonValue v when v.TryGetValue<double>(out var d) => d,
        JsonValue v when v.TryGetValue<bool>(out var b) => b ? 1 : 0,
        JsonValue v => v.ToString(),
        _ => n.ToJsonString(),
    };
}
