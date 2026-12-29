using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;
using System.Threading.Channels;
using PadX.App.Services;
using PadX.Core;
using Xunit;

namespace PadX.App.Tests;

public sealed class DiagnosticPipeTests
{
    [Fact]
    public async Task DisconnectReconnectAndHiddenHeartbeatUseSameAttachment()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        var monitor = new TouchMonitor(new Immediate());
        var updates = Channel.CreateUnbounded<TouchDiagnostics?>();
        monitor.Changed += packet => updates.Writer.TryWrite(packet);
        var start = new ProcessStartInfo();
        // Windows CI exercises the real process/session queries with a same-process pipe.
        var peer = new ReaderPeer();
        using var current = Process.GetCurrentProcess();
        peer.Bind(current);
        using var connection = monitor.Attach(start, (pipe, cancellation) =>
            OperatingSystem.IsWindows() ? peer.AcceptAsync(pipe, cancellation) : Task.FromResult(true));

        async Task Exchange(bool hidden)
        {
            using var client = new NamedPipeClientStream(".", start.Environment["PADX_TOUCH_PIPE"]!,
                PipeDirection.InOut, PipeOptions.Asynchronous);
            await client.ConnectAsync(token);
            monitor.Hidden = hidden;
            monitor.Preview = true;
            var sample = new TouchDiagnostics(DateTimeOffset.UtcNow, true, "profile", [], "", "", "", false, []);
            using var output = new StreamWriter(client, leaveOpen: true) { AutoFlush = true };
            await output.WriteLineAsync(JsonSerializer.Serialize(sample).AsMemory(), token);
            var reply = new byte[1];
            await client.ReadExactlyAsync(reply, token);
            Assert.Equal(hidden ? 2 : 1, reply[0]);
            if (!hidden) Assert.Equal("profile", (await updates.Reader.ReadAsync(token))?.Profile);
            Assert.False(updates.Reader.TryRead(out _));
        }

        foreach (bool hidden in new[] { false, true, false })
        {
            await Exchange(hidden);
            Assert.Null(await updates.Reader.ReadAsync(token));
        }
        connection.Dispose();
        Assert.Null(await updates.Reader.ReadAsync(token));
    }

    [Fact]
    public async Task ShutdownCancelsAnOutstandingUiDispatch()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var blocked = new Blocked();
        var monitor = new TouchMonitor(blocked);
        var start = new ProcessStartInfo();
        using var connection = monitor.Attach(start, (_, _) => Task.FromResult(true));
        using var client = new NamedPipeClientStream(".", start.Environment["PADX_TOUCH_PIPE"]!,
            PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(timeout.Token);
        var sample = new TouchDiagnostics(DateTimeOffset.UtcNow, true, "profile", [], "", "", "", false, []);
        await client.WriteAsync(System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(sample) + "\n"), timeout.Token);
        await blocked.Started.Task.WaitAsync(timeout.Token);
        connection.Dispose();
        await blocked.Stopped.Task.WaitAsync(timeout.Token);
    }

    private sealed class Immediate : IUiDispatcher
    {
        public void Post(Action action) => action();
        public Task InvokeAsync(Action action, CancellationToken token) { action(); return Task.CompletedTask; }
    }

    private sealed class Blocked : IUiDispatcher
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Stopped { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Post(Action action) => action();
        public async Task InvokeAsync(Action action, CancellationToken token)
        {
            Started.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, token); }
            finally { Stopped.TrySetResult(); }
        }
    }
}
