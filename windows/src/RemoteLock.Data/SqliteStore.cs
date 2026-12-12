using System.Globalization;
using Microsoft.Data.Sqlite;
using RemoteLock.Core;

namespace RemoteLock.Data;

/// <summary>SQLite storage. Safe to share between the tray app and the lock screen process.</summary>
public sealed class SqliteStore : IStore
{
    private readonly string _connectionString;

    public SqliteStore(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = path, DefaultTimeout = 5 }.ToString();
        Execute("PRAGMA journal_mode=WAL");
        Execute("CREATE TABLE IF NOT EXISTS settings (key TEXT PRIMARY KEY, value TEXT NOT NULL)");
        Execute("""
            CREATE TABLE IF NOT EXISTS devices (
                id TEXT PRIMARY KEY, name TEXT NOT NULL, public_key TEXT NOT NULL,
                paired_at TEXT NOT NULL, last_seen TEXT)
            """);
        Execute("""
            CREATE TABLE IF NOT EXISTS activity (
                id INTEGER PRIMARY KEY AUTOINCREMENT, at TEXT NOT NULL, kind TEXT NOT NULL,
                text TEXT NOT NULL, detail TEXT, count INTEGER NOT NULL DEFAULT 1)
            """);
        try { Execute("ALTER TABLE activity ADD COLUMN photo TEXT"); }
        catch (SqliteException) { /* already there */ }
    }

    public void AddActivity(ActivityEntry e)
    {
        Execute("INSERT INTO activity (at, kind, text, detail, count, photo) VALUES ($p0, $p1, $p2, $p3, $p4, $p5)",
            Text(e.At), e.Kind, e.Text, e.Detail, e.Count, e.Photo);
        Execute("DELETE FROM activity WHERE id <= (SELECT MAX(id) FROM activity) - $p0", ActivityLog.Keep);
    }

    public void UpdateActivity(ActivityEntry e) =>
        Execute("UPDATE activity SET at = $p1, text = $p2, detail = $p3, count = $p4, photo = $p5 WHERE id = $p0",
            e.Id, Text(e.At), e.Text, e.Detail, e.Count, e.Photo);

    public IReadOnlyList<ActivityEntry> ListActivity(int limit)
    {
        using var db = Open();
        using var command = Command(db, "SELECT id, at, kind, text, detail, count, photo FROM activity ORDER BY id DESC LIMIT $p0", limit);
        using var r = command.ExecuteReader();
        var list = new List<ActivityEntry>();
        while (r.Read())
            list.Add(new(r.GetInt64(0), Time(r.GetString(1)), r.GetString(2), r.GetString(3),
                r.IsDBNull(4) ? null : r.GetString(4), r.GetInt32(5), r.IsDBNull(6) ? null : r.GetString(6)));
        return list;
    }

    public string? GetSetting(string key)
    {
        using var db = Open();
        using var command = Command(db, "SELECT value FROM settings WHERE key = $p0", key);
        return command.ExecuteScalar() as string;
    }

    public void SetSetting(string key, string? value)
    {
        if (value is null) Execute("DELETE FROM settings WHERE key = $p0", key);
        else Execute("INSERT INTO settings (key, value) VALUES ($p0, $p1) ON CONFLICT(key) DO UPDATE SET value = $p1", key, value);
    }

    public void AddDevice(PairedDevice d) => Execute(
        "INSERT OR REPLACE INTO devices VALUES ($p0, $p1, $p2, $p3, $p4)",
        d.Id, d.Name, d.PublicKey, Text(d.PairedAt), d.LastSeen is { } seen ? Text(seen) : null);

    public PairedDevice? GetDevice(string id) => Query("SELECT * FROM devices WHERE id = $p0", id).FirstOrDefault();

    public IReadOnlyList<PairedDevice> ListDevices() => Query("SELECT * FROM devices ORDER BY paired_at");

    public void RemoveDevice(string id) => Execute("DELETE FROM devices WHERE id = $p0", id);

    public void TouchDevice(string id, DateTimeOffset seen) =>
        Execute("UPDATE devices SET last_seen = $p1 WHERE id = $p0", id, Text(seen));

    private static string Text(DateTimeOffset t) => t.ToString("O", CultureInfo.InvariantCulture);
    private static DateTimeOffset Time(string t) => DateTimeOffset.Parse(t, CultureInfo.InvariantCulture);

    private List<PairedDevice> Query(string sql, params object?[] values)
    {
        using var db = Open();
        using var command = Command(db, sql, values);
        using var r = command.ExecuteReader();
        var list = new List<PairedDevice>();
        while (r.Read())
            list.Add(new(r.GetString(0), r.GetString(1), r.GetString(2), Time(r.GetString(3)),
                r.IsDBNull(4) ? null : Time(r.GetString(4))));
        return list;
    }

    private void Execute(string sql, params object?[] values)
    {
        using var db = Open();
        using var command = Command(db, sql, values);
        command.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(_connectionString);
        db.Open();
        return db;
    }

    private static SqliteCommand Command(SqliteConnection db, string sql, params object?[] values)
    {
        var command = db.CreateCommand();
        command.CommandText = sql;
        for (var i = 0; i < values.Length; i++) command.Parameters.AddWithValue($"$p{i}", values[i] ?? DBNull.Value);
        return command;
    }
}
