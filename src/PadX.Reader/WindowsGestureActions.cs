#if WINDOWS
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Globalization;
using PadX.Core;

internal sealed class WindowsGestureActions(TouchHistory history, ScreenshotSound shutter) : IGestureActions
{
    public void Send(KeyboardShortcut shortcut)
    {
        var capture = shutter.BeforeShortcut(shortcut);
        shortcut.Dispatch(key => GetAsyncKeyState(key) < 0, (key, down) =>
        {
            var input = new Input { Type = 1, Key = (ushort)key,
                Flags = (down ? 0u : 2u) | (key is >= 33 and <= 40 or 45 or 46 or 91 ? 1u : 0u) };
            return SendInput(1, ref input, Marshal.SizeOf<Input>()) == 1;
        });
        shutter.AfterShortcut(capture);
        history.Add("Shortcut sent");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        private Payload data;
        public ushort Key { set => data.Key = value; }
        public uint Flags { set => data.Flags = value; }
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct Payload
    {
        [FieldOffset(0)] public ushort Key;
        [FieldOffset(4)] public uint Flags;
        // INPUT's union also contains MOUSEINPUT, including its pointer-sized extra info.
        [FieldOffset(0)] private MouseInput mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int X, Y;
        public uint Data, Flags, Time;
        public nuint Extra;
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")]
    private static extern uint SendInput(uint count, ref Input input, int size);

    public async Task<IClipboardGesture> OpenClipboardAsync(CancellationToken cancellation)
    {
        var name = Environment.GetEnvironmentVariable("PADX_CLIPBOARD_PIPE");
        if (string.IsNullOrEmpty(name))
            throw new InvalidOperationException("Start Reader from PadX to use Clipboard History.");
        var client = DesktopPeer.Create(name);
        try
        {
            await client.ConnectAsync(2000, cancellation);
            DesktopPeer.Verify(client);
            var session = new Session(client, history);
            await session.Exchange("OPEN", cancellation);
            history.Add("Clipboard history opened");
            return session;
        }
        catch { client.Dispose(); throw; }
    }

    private sealed class Session(NamedPipeClientStream pipe, TouchHistory history) : IClipboardGesture
    {
        private readonly ProtocolLines reader = new(new StreamReader(pipe), 16);
        private readonly StreamWriter writer = new(pipe) { AutoFlush = true };
        private bool committed;

        public async Task Exchange(string command, CancellationToken cancellation)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            deadline.CancelAfter(TimeSpan.FromSeconds(6));
            await writer.WriteLineAsync(command.AsMemory(), deadline.Token);
            if (await reader.ReadAsync(deadline.Token) != "OK")
                throw new InvalidOperationException("Clipboard History unavailable. Check the PadX notice.");
        }

        public Task MoveAsync(double offset, CancellationToken cancellation) =>
            Exchange("MOVE " + offset.ToString("R", CultureInfo.InvariantCulture), cancellation);

        public async Task CommitAsync(double offset, CancellationToken cancellation)
        {
            await Exchange("COMMIT " + offset.ToString("R", CultureInfo.InvariantCulture), cancellation);
            committed = true;
            history.Add("Clipboard item selected");
        }

        public ValueTask DisposeAsync()
        {
            pipe.Dispose();
            if (!committed)
                history.Add("Clipboard selection cancelled");
            return ValueTask.CompletedTask;
        }
    }
}
#endif
