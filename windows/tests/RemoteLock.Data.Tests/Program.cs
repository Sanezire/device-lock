using RemoteLock.Core;
using RemoteLock.Data;

var path = Path.Combine(Path.GetTempPath(), $"remotelock-{Guid.NewGuid():N}.db");
void Check(bool condition, string what) { if (!condition) throw new Exception(what); }

var store = new SqliteStore(path);
store.SetSetting("a", "1");
store.SetSetting("a", "2");
var paired = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
store.AddDevice(new PairedDevice("d1", "Phone's \"name\"", "key", paired, null));

var reopened = new SqliteStore(path);
Check(reopened.GetSetting("a") == "2", "setting");
Check(reopened.GetDevice("d1") is { Name: "Phone's \"name\"", LastSeen: null } d && d.PairedAt == paired, "device");
reopened.TouchDevice("d1", paired.AddHours(1));
Check(reopened.ListDevices().Single().LastSeen == paired.AddHours(1), "last seen");
reopened.RemoveDevice("d1");
reopened.SetSetting("a", null);
Check(reopened.GetDevice("d1") is null && reopened.GetSetting("a") is null, "delete");
Console.WriteLine("SQLite store tests passed.");
