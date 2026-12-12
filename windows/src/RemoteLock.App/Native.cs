using System.ComponentModel;
using System.Runtime.InteropServices;

namespace RemoteLock.App;

/// <summary>Documented Win32 desktop, process and power calls.</summary>
internal static class Native
{
    public const string DefaultDesktop = "Default";
    private const uint GenericAll = 0x10000000;
    private const uint DesktopSwitch = 0x0100;
    private const uint DesktopReadObjects = 0x0001;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateDesktopW(string name, IntPtr device, IntPtr mode, int flags, uint access, IntPtr security);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenDesktopW(string name, int flags, bool inherit, uint access);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr OpenInputDesktop(int flags, bool inherit, uint access);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool SwitchDesktop(IntPtr desktop);
    [DllImport("user32.dll")] public static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetUserObjectInformationW(IntPtr handle, int index, char[] info, int length, out int needed);
    [DllImport("user32.dll")] public static extern bool LockWorkStation();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr icon);
    [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo { public uint Size; public uint Time; }

    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInputInfo info);

    /// <summary>How long since the last keyboard or mouse input in this session.</summary>
    public static TimeSpan IdleTime()
    {
        var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        return GetLastInputInfo(ref info) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.Time)) : TimeSpan.Zero;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size;
        public string? Reserved;
        public string? Desktop;
        public string? Title;
        public int X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        public short ShowWindow, Reserved2Size;
        public IntPtr Reserved2, StdInput, StdOutput, StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr Process, Thread;
        public int ProcessId, ThreadId;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessW(string application, char[] commandLine, IntPtr processSecurity, IntPtr threadSecurity,
        bool inheritHandles, uint flags, IntPtr environment, string? directory, ref StartupInfo startup, out ProcessInformation process);
    [DllImport("kernel32.dll")] public static extern bool TerminateProcess(IntPtr process, uint exitCode);
    [DllImport("kernel32.dll")] public static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll")] public static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode);
    [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr handle);

    public static IntPtr CreateDesktop(string name)
    {
        var handle = CreateDesktopW(name, IntPtr.Zero, IntPtr.Zero, 0, GenericAll, IntPtr.Zero);
        return handle != IntPtr.Zero ? handle : throw new Win32Exception();
    }

    public static (IntPtr Handle, int Id) StartOnDesktop(string executable, string arguments, string desktop)
    {
        var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Desktop = $@"winsta0\{desktop}" };
        var commandLine = $"\"{executable}\" {arguments}\0".ToCharArray();
        if (!CreateProcessW(executable, commandLine, IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, null, ref startup, out var info))
            throw new Win32Exception();
        CloseHandle(info.Thread);
        return (info.Process, info.ProcessId);
    }

    /// <summary>Fails while Windows is showing its own secure screen.</summary>
    public static bool SwitchToDefault()
    {
        var desktop = OpenDesktopW(DefaultDesktop, 0, false, DesktopSwitch);
        if (desktop == IntPtr.Zero) return false;
        try { return SwitchDesktop(desktop); }
        finally { CloseDesktop(desktop); }
    }

    /// <summary>Never leaves the user on an empty desktop: keeps trying until Windows allows the switch.</summary>
    public static async Task ReturnToDefaultAsync()
    {
        while (!SwitchToDefault()) await Task.Delay(500).ConfigureAwait(false);
    }

    public static string? InputDesktopName()
    {
        var desktop = OpenInputDesktop(0, false, DesktopReadObjects);
        if (desktop == IntPtr.Zero) return null;
        try
        {
            var buffer = new char[256];
            return GetUserObjectInformationW(desktop, 2 /* UOI_NAME */, buffer, buffer.Length * 2, out _)
                ? new string(buffer).TrimEnd('\0').Split('\0')[0] : null;
        }
        finally { CloseDesktop(desktop); }
    }

    /// <summary>Keeps the laptop reachable by the phone while locked. Call from the same thread each time.</summary>
    public static void KeepAwake(bool on) => SetThreadExecutionState(on ? 0x80000001u : 0x80000000u);
}
