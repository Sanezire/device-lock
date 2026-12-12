using System.Text.Json;

namespace RemoteLock.App;

/// <summary>
/// Copied text between the phone and the laptop, while the phone is controlling it. The clipboard needs an STA
/// thread, so each access runs on a short-lived one. Contents are never logged.
/// </summary>
public static class ClipboardBridge
{
    public const int MaxLength = 10_000;

    /// <summary>Handles "clip" (phone to laptop, optionally pasted) and "getclip" (laptop to phone). False if not one of those.</summary>
    public static bool TryHandle(string json, RemoteInput input, Action<object> reply)
    {
        if (json.Length > 64 * 1024 || !json.Contains("clip", StringComparison.Ordinal)) return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var m = doc.RootElement;
            switch (m.GetProperty("t").GetString())
            {
                case "clip":
                    var text = m.GetProperty("s").GetString() ?? "";
                    if (text.Length == 0 || text.Length > MaxLength) return true;
                    if (!OnSta(() => System.Windows.Clipboard.SetText(text))) { reply(new { t = "clipError", reason = "The laptop's clipboard is busy. Try again." }); return true; }
                    if (m.TryGetProperty("paste", out var paste) && paste.GetBoolean()) input.Paste();
                    reply(new { t = "clipSent" });
                    return true;
                case "getclip":
                    string? copied = null;
                    var ok = OnSta(() => copied = System.Windows.Clipboard.ContainsText() ? System.Windows.Clipboard.GetText() : null);
                    if (!ok) reply(new { t = "clipError", reason = "The laptop's clipboard is busy. Try again." });
                    else if (string.IsNullOrEmpty(copied)) reply(new { t = "clipError", reason = "Nothing is copied on the laptop." });
                    else reply(new { t = "clip", s = copied.Length > MaxLength ? copied[..MaxLength] : copied });
                    return true;
            }
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { return true; }
        return false;
    }

    private static bool OnSta(Action action)
    {
        var ok = false;
        var thread = new Thread(() =>
        {
            // Another app can hold the clipboard for a moment; try a few times.
            for (var i = 0; i < 5 && !ok; i++)
            {
                try { action(); ok = true; }
                catch (System.Runtime.InteropServices.ExternalException) { Thread.Sleep(50); }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(2000);
        return ok;
    }
}
