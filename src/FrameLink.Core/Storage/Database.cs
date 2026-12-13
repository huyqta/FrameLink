using System.Data;
using System.Reflection;
using Dapper;
using Microsoft.Data.Sqlite;

namespace FrameLink.Core.Storage;

/// <summary>
/// Mở SQLite ở %LOCALAPPDATA%\FrameLink\framelink.db, bật WAL + khoá ngoại,
/// chạy migration theo PRAGMA user_version (mỗi file Migrations/NNN_*.sql là một phiên bản).
/// </summary>
public sealed class Database
{
    private readonly string _connectionString;

    static Database()
    {
        DefaultTypeMap.MatchNamesWithUnderscores = true;
        SqlMapper.AddTypeHandler(new BoolHandler());
    }

    public string Path { get; }

    public Database(string path)
    {
        Path = path;
        if (path != ":memory:") Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            ForeignKeys = true,
        }.ToString();
    }

    public static string DefaultDataDirectory =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FrameLink");

    public SqliteConnection Open()
    {
        var c = new SqliteConnection(_connectionString);
        c.Open();
        c.Execute("PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000;");
        return c;
    }

    /// <summary>Chạy các migration còn thiếu. Trả về user_version sau khi chạy.</summary>
    public int Migrate()
    {
        using var c = Open();
        c.Execute("PRAGMA journal_mode=WAL;");
        var current = c.ExecuteScalar<int>("PRAGMA user_version;");
        foreach (var (version, sql) in LoadMigrations().Where(m => m.Version > current))
        {
            using var tx = c.BeginTransaction();
            c.Execute(sql, transaction: tx);
            c.Execute($"PRAGMA user_version = {version};", transaction: tx);
            tx.Commit();
            current = version;
        }
        return current;
    }

    private static IEnumerable<(int Version, string Sql)> LoadMigrations()
    {
        var asm = Assembly.GetExecutingAssembly();
        return asm.GetManifestResourceNames()
            .Where(n => n.Contains(".Migrations.") && n.EndsWith(".sql"))
            .Select(n =>
            {
                var file = n[(n.IndexOf(".Migrations.", StringComparison.Ordinal) + 12)..];
                var version = int.Parse(file.Split('_')[0]);
                using var s = asm.GetManifestResourceStream(n)!;
                using var r = new StreamReader(s);
                return (version, r.ReadToEnd());
            })
            .OrderBy(m => m.version);
    }

    public static string Now() => DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");

    private sealed class BoolHandler : SqlMapper.TypeHandler<bool>
    {
        public override bool Parse(object value) => Convert.ToInt64(value) != 0;
        public override void SetValue(IDbDataParameter parameter, bool value) => parameter.Value = value ? 1 : 0;
    }
}
