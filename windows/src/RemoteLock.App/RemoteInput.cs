using System.Runtime.InteropServices;
using System.Text.Json;
using Forms = System.Windows.Forms;

namespace RemoteLock.App;

/// <summary>
/// Turns the phone's control messages into mouse and keyboard input with SendInput. Positions are fractions
/// (0 to 1) of the main screen, the one the screen view shows. Windows itself refuses to let this reach
/// windows running as administrator, its sign-in and security screens, and Ctrl+Alt+Del.
/// </summary>
public sealed class RemoteInput
{
    private const int MaxText = 200;
    private bool _leftDown;
    private bool _rightDown;

    /// <summary>Applies one message. Returns false for anything malformed (ignored).</summary>
    public bool Apply(string json)
    {
        if (json.Length > 2048) return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var m = doc.RootElement;
            var type = m.GetProperty("t").GetString();
            switch (type)
            {
                case "move": MoveTo(m); return true;
                case "down": MoveTo(m); Button(m, down: true); return true;
                case "up": MoveTo(m); Button(m, down: false); return true;
                case "click":
                    MoveTo(m);
                    Button(m, down: true);
                    Button(m, down: false);
                    return true;
                case "wheel":
                    MoveTo(m);
                    var dy = Math.Clamp(m.TryGetProperty("dy", out var y) ? y.GetInt32() : 0, -1200, 1200);
                    var dx = Math.Clamp(m.TryGetProperty("dx", out var x) ? x.GetInt32() : 0, -1200, 1200);
                    if (dy != 0) Send(Mouse(MouseWheel, data: dy));
                    if (dx != 0) Send(Mouse(MouseHWheel, data: dx));
                    return true;
                case "text":
                    var text = m.GetProperty("s").GetString() ?? "";
                    if (text.Length > MaxText) return false;
                    TypeText(text);
                    return true;
                case "key":
                    var key = m.GetProperty("k").GetString() ?? "";
                    var mods = m.TryGetProperty("mods", out var list) && list.ValueKind == JsonValueKind.Array
                        ? list.EnumerateArray().Select(e => e.GetString() ?? "").ToList() : [];
                    return PressKey(key, mods);
            }
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { }
        return false;
    }

    /// <summary>Ctrl+V into whatever has focus.</summary>
    public void Paste() => PressKey("v", ["ctrl"]);

    /// <summary>Lets go of any button still held, so control never ends mid-drag.</summary>
    public void ReleaseAll()
    {
        if (_leftDown) Send(Mouse(LeftUp));
        if (_rightDown) Send(Mouse(RightUp));
        _leftDown = _rightDown = false;
    }

    private static void MoveTo(JsonElement m)
    {
        if (!m.TryGetProperty("x", out var xs) || !m.TryGetProperty("y", out var ys)) return;
        var fx = Math.Clamp(xs.GetDouble(), 0, 1);
        var fy = Math.Clamp(ys.GetDouble(), 0, 1);
        var screen = Forms.Screen.PrimaryScreen!.Bounds;
        var virt = Forms.SystemInformation.VirtualScreen;
        var px = screen.Left + fx * (screen.Width - 1);
        var py = screen.Top + fy * (screen.Height - 1);
        // Absolute input is in 0..65535 across the whole virtual desktop (all monitors).
        var ax = (int)Math.Round((px - virt.Left) * 65535.0 / Math.Max(1, virt.Width - 1));
        var ay = (int)Math.Round((py - virt.Top) * 65535.0 / Math.Max(1, virt.Height - 1));
        Send(Mouse(Move | Absolute | VirtualDesk, ax, ay));
    }

    private void Button(JsonElement m, bool down)
    {
        var right = m.TryGetProperty("b", out var b) && b.GetString() == "r";
        if (right) { _rightDown = down; Send(Mouse(down ? RightDown : RightUp)); }
        else { _leftDown = down; Send(Mouse(down ? LeftDown : LeftUp)); }
    }

    private static void TypeText(string text)
    {
        var inputs = new List<Input>();
        foreach (var c in text)
        {
            if (c == '\n' || c == '\r') { inputs.Add(Key(0x0D, false)); inputs.Add(Key(0x0D, true)); continue; }
            if (char.IsControl(c)) continue;
            inputs.Add(Unicode(c, up: false));
            inputs.Add(Unicode(c, up: true));
        }
        if (inputs.Count > 0) Send([.. inputs]);
    }

    private static readonly Dictionary<string, ushort> Keys = new()
    {
        ["esc"] = 0x1B, ["tab"] = 0x09, ["enter"] = 0x0D, ["backspace"] = 0x08, ["delete"] = 0x2E, ["space"] = 0x20,
        ["left"] = 0x25, ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28,
        ["home"] = 0x24, ["end"] = 0x23, ["pageup"] = 0x21, ["pagedown"] = 0x22, ["win"] = 0x5B,
    };

    private static readonly HashSet<ushort> Extended = [0x2E, 0x25, 0x26, 0x27, 0x28, 0x24, 0x23, 0x21, 0x22, 0x5B];

    private static readonly Dictionary<string, ushort> Modifiers = new()
    {
        ["ctrl"] = 0x11, ["alt"] = 0x12, ["shift"] = 0x10, ["win"] = 0x5B,
    };

    private static bool PressKey(string name, List<string> mods)
    {
        ushort vk;
        if (Keys.TryGetValue(name, out var known)) vk = known;
        else if (name.Length == 1 && char.IsAsciiLetterOrDigit(name[0])) vk = char.ToUpperInvariant(name[0]);
        else if (name.Length is 2 or 3 && name[0] == 'f' && int.TryParse(name[1..], out var f) && f is >= 1 and <= 12) vk = (ushort)(0x6F + f);
        else return false;

        var held = mods.Where(Modifiers.ContainsKey).Distinct().Select(n => Modifiers[n]).Where(m => m != vk).ToList();
        var inputs = new List<Input>();
        inputs.AddRange(held.Select(m => Key(m, false)));
        inputs.Add(Key(vk, false));
        inputs.Add(Key(vk, true));
        inputs.AddRange(Enumerable.Reverse(held).Select(m => Key(m, true)));
        Send([.. inputs]);
        return true;
    }

    // ---- SendInput ----

    private const uint Move = 0x0001, LeftDown = 0x0002, LeftUp = 0x0004, RightDown = 0x0008, RightUp = 0x0010;
    private const uint MouseWheel = 0x0800, MouseHWheel = 0x1000, VirtualDesk = 0x4000, Absolute = 0x8000;
    private const uint KeyUp = 0x0002, KeyUnicode = 0x0004, KeyExtended = 0x0001;

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput { public int Dx, Dy; public int Data; public uint Flags, Time; public IntPtr Extra; }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput { public ushort Vk, Scan; public uint Flags, Time; public IntPtr Extra; }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion { [FieldOffset(0)] public MouseInput Mouse; [FieldOffset(0)] public KeyboardInput Keyboard; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input { public uint Type; public InputUnion U; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    private static Input Mouse(uint flags, int x = 0, int y = 0, int data = 0) =>
        new() { Type = 0, U = new InputUnion { Mouse = new MouseInput { Dx = x, Dy = y, Data = data, Flags = flags } } };

    private static Input Key(ushort vk, bool up) => new()
    {
        Type = 1,
        U = new InputUnion { Keyboard = new KeyboardInput { Vk = vk, Flags = (up ? KeyUp : 0) | (Extended.Contains(vk) ? KeyExtended : 0) } },
    };

    private static Input Unicode(char c, bool up) =>
        new() { Type = 1, U = new InputUnion { Keyboard = new KeyboardInput { Scan = c, Flags = KeyUnicode | (up ? KeyUp : 0) } } };

    private static void Send(params Input[] inputs) => SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
}
