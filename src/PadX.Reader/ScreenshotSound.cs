#if WINDOWS
using System.Diagnostics;
using System.Media;
using System.Runtime.InteropServices;
using PadX.Core;

internal sealed class ScreenshotSound : IDisposable
{
    private volatile bool enabled;
    private int generation;
    public bool Enabled
    {
        get => enabled;
        set
        {
            enabled = value;
            if (!value) Interlocked.Increment(ref generation);
        }
    }

    public uint? BeforeShortcut(KeyboardShortcut shortcut) =>
        Enabled && shortcut is { Key: "S", Modifiers: "Win+Shift" or "Shift+Win" }
            ? GetClipboardSequenceNumber() : null;

    public void AfterShortcut(uint? previous)
    {
        if (previous is not { } sequence || !Enabled) return;
        int current = Interlocked.Increment(ref generation);
        _ = WatchCaptureAsync(current, sequence);
    }

    // Win+Shift+S launches a picker. Only signal a new bitmap from the Windows
    // capture tool. No clipboard content is opened or retained.
    private async Task WatchCaptureAsync(int current, uint sequence)
    {
        try
        {
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed < TimeSpan.FromSeconds(60))
            {
                await Task.Delay(75).ConfigureAwait(false);
                if (!Enabled || current != Volatile.Read(ref generation)) return;
                if (GetClipboardSequenceNumber() == sequence) continue;
                const uint bitmap = 2, dib = 8, dibV5 = 17;
                if (!IsClipboardFormatAvailable(bitmap) && !IsClipboardFormatAvailable(dib) &&
                    !IsClipboardFormatAvailable(dibV5)) return;
                GetWindowThreadProcessId(GetClipboardOwner(), out int pid);
                if (pid <= 0) return;
                using var owner = Process.GetProcessById(pid);
                if (owner.ProcessName is not ("SnippingTool" or "ScreenClippingHost" or "ScreenSketch")) return;
                using var stream = typeof(ScreenshotSound).Assembly.GetManifestResourceStream("PadX.Shutter.wav");
                if (stream == null) return;
                using var player = new SoundPlayer(stream);
                if (Enabled && current == Volatile.Read(ref generation)) player.PlaySync();
                return;
            }
        }
        catch (Exception)
        {
            // The capture owner may have exited or audio may be unavailable.
            Trace.TraceWarning("Screenshot sound unavailable.");
        }
    }

    public void Dispose() => Enabled = false;

    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")] private static extern nint GetClipboardOwner();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out int processId);
}
#endif
