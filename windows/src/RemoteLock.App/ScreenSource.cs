using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using SIPSorceryMedia.Abstractions;
using SIPSorceryMedia.Encoders;

namespace RemoteLock.App;

/// <summary>
/// Captures whatever Windows is showing, including the RemoteLock lock screen (which lives on its own
/// desktop), and encodes it as VP8 at a few frames per second.
/// </summary>
public sealed class ScreenSource : IDisposable
{
    /// <summary>8 normally; faster while the phone is controlling the laptop, so it doesn't feel laggy.</summary>
    public int FramesPerSecond { get; set; } = 8;
    private const int MaxWidth = 1280;
    private const uint DesktopReadAll = 0x02000000; // MAXIMUM_ALLOWED

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr OpenInputDesktop(int flags, bool inherit, uint access);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetThreadDesktop(IntPtr desktop);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);

    private readonly VpxVideoEncoder _encoder = new();
    private readonly Action<uint, byte[]> _send;
    private Thread? _thread;
    private volatile bool _running;

    /// <param name="send">Receives (RTP duration, encoded VP8 frame).</param>
    public ScreenSource(Action<uint, byte[]> send) => _send = send;

    public void Start()
    {
        if (_running) return;
        _running = true;
        _encoder.ForceKeyFrame();
        // A dedicated thread with no windows, so it may attach itself to whichever desktop is showing.
        _thread = new Thread(Run) { IsBackground = true, Name = "Screen capture" };
        _thread.Start();
    }

    public void Stop()
    {
        _running = false;
        _thread?.Join(1000);
        _thread = null;
    }

    private void Run()
    {
        var attached = IntPtr.Zero;
        try
        {
            while (_running)
            {
                var started = DateTime.UtcNow;
                var interval = TimeSpan.FromSeconds(1.0 / Math.Clamp(FramesPerSecond, 1, 30));
                // Follow the input desktop: the normal desktop, or the lock screen's private one. Windows' own
                // secure screens can't be opened; those frames are simply skipped.
                var input = OpenInputDesktop(0, false, DesktopReadAll);
                if (input != IntPtr.Zero)
                {
                    if (SetThreadDesktop(input))
                    {
                        if (attached != IntPtr.Zero) CloseDesktop(attached);
                        attached = input;
                    }
                    else CloseDesktop(input);
                    try { CaptureAndSend(); }
                    catch (Exception e) when (e is ExternalException or ArgumentException) { /* screen changing; next frame */ }
                }
                var left = interval - (DateTime.UtcNow - started);
                if (left > TimeSpan.Zero) Thread.Sleep(left);
            }
        }
        catch (Exception e) { Log.Error("Screen capture stopped", e); }
        finally { if (attached != IntPtr.Zero) CloseDesktop(attached); }
    }

    private void CaptureAndSend()
    {
        var bounds = System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
        var width = Math.Min(MaxWidth, bounds.Width) & ~1;
        var height = (int)((long)bounds.Height * width / bounds.Width) & ~1;

        using var full = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(full))
            g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size, CopyPixelOperation.SourceCopy);
        using var frame = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(frame))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
            g.DrawImage(full, 0, 0, width, height);
        }

        var data = frame.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        byte[] bgra;
        try
        {
            bgra = new byte[width * height * 4];
            for (var y = 0; y < height; y++) Marshal.Copy(data.Scan0 + y * data.Stride, bgra, y * width * 4, width * 4);
        }
        finally { frame.UnlockBits(data); }

        var encoded = _encoder.EncodeVideo(width, height, bgra, VideoPixelFormatsEnum.Bgra, VideoCodecsEnum.VP8);
        if (encoded is { Length: > 0 }) _send((uint)(90000 / Math.Clamp(FramesPerSecond, 1, 30)), encoded);
    }

    public void Dispose()
    {
        Stop();
        _encoder.Dispose();
    }
}
