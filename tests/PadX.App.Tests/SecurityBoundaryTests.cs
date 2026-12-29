using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;
using PadX.App.Services;
using PadX.Core;
using PadX.Core.Configuration;
using Xunit;

namespace PadX.App.Tests;

public sealed class SecurityBoundaryTests
{
    [Fact]
    public void ProcessAndSessionMustMatchTheLiveOwnedChild()
    {
        Assert.True(ReaderPeer.Matches(42, 3, false, 42, 3));
        Assert.False(ReaderPeer.Matches(42, 3, false, 41, 3));
        Assert.False(ReaderPeer.Matches(42, 3, false, 42, 4));
        Assert.False(ReaderPeer.Matches(42, 3, true, 42, 3));
        Assert.False(ReaderPeer.Matches(0, 3, false, 0, 3));
    }

    [Fact]
    public void BundleChecksRejectAlternatePathsEmptyFilesAndMissingReaders()
    {
        var root = Directory.CreateTempSubdirectory("PadX security ");
        try
        {
            var file = Path.Combine(root.CreateSubdirectory("reader").FullName, "PadX.Reader.exe");
            void Verify(string path) => ReaderChildProcess.VerifyBundle(root.FullName, path);
            Assert.Throws<InvalidOperationException>(() => Verify(file));
            File.WriteAllBytes(file, []);
            Assert.Throws<InvalidOperationException>(() => Verify(file));
            File.WriteAllText(file, "path check only");
            Verify(file);
            var other = Path.Combine(root.FullName, "PadX.Reader.exe");
            File.Copy(file, other);
            Assert.Throws<InvalidOperationException>(() => Verify(other));
            Assert.Throws<InvalidOperationException>(() => Verify("reader/PadX.Reader.exe"));
            if (!OperatingSystem.IsWindows())
            {
                File.Delete(file);
                File.CreateSymbolicLink(file, other);
                Assert.Throws<InvalidOperationException>(() => Verify(file));
            }
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void DiagnosticParserRejectsAmbiguousAndUnsafePayloads()
    {
        var sample = new TouchDiagnostics(DateTimeOffset.UtcNow, true, "Default", [], "gesture", "", "", false, []);
        string json = JsonSerializer.Serialize(sample);
        Assert.Equal(sample.Profile, TouchMonitor.Parse(json).Profile);
        Assert.Throws<JsonException>(() => TouchMonitor.Parse("{\"Preview\":true," + json[1..]));
        Assert.Throws<JsonException>(() => TouchMonitor.Parse("{}"));
        foreach (var bad in new[] { sample with { Events = null! }, sample with { Fingers = [null!] },
            sample with { Profile = "two\nlines" }, sample with { Events = new DiagnosticEvent[33] } })
            Assert.Throws<InvalidDataException>(() => TouchMonitor.Parse(JsonSerializer.Serialize(bad)));
    }

    [Fact]
    public async Task RejectedDiagnosticClientNeverReceivesPreviewAndAuthorizedReconnectWorks()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = deadline.Token;
        var monitor = new TouchMonitor(new Immediate()) { Preview = true };
        int attempts = 0, delivered = 0;
        monitor.Changed += packet => { if (packet != null) delivered++; };
        var start = new ProcessStartInfo();
        using var attachment = monitor.Attach(start, (_, _) => Task.FromResult(++attempts == 2));
        NamedPipeClientStream Client() => new(".", start.Environment["PADX_TOUCH_PIPE"]!,
            PipeDirection.InOut, PipeOptions.Asynchronous);
        using (var denied = Client())
        {
            await denied.ConnectAsync(token);
            try { Assert.Equal(0, await denied.ReadAsync(new byte[1], token)); }
            catch (IOException) { /* A rejected pipe can be reset instead of returning EOF. */ }
        }
        Assert.Equal(0, delivered);
        using var accepted = Client();
        await accepted.ConnectAsync(token);
        var packet = new TouchDiagnostics(DateTimeOffset.UtcNow, true, "Default", [], "", "", "", false, []);
        await accepted.WriteAsync(System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(packet) + "\n"), token);
        var result = new byte[1];
        await accepted.ReadExactlyAsync(result, token);
        Assert.Equal(1, result[0]);
        Assert.Equal(1, delivered);
    }

    [Fact]
    public async Task SupersededSessionCannotDispatchOrReceivePreviewState()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = deadline.Token;
        var monitor = new TouchMonitor(new Immediate()) { Preview = true };
        int presented = 0;
        monitor.Changed += value => { if (value != null) Interlocked.Increment(ref presented); };
        var old = new ProcessStartInfo();
        using var first = monitor.Attach(old, (_, _) => Task.FromResult(true));
        using var client = new NamedPipeClientStream(".", old.Environment["PADX_TOUCH_PIPE"]!,
            PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(token);
        using var second = monitor.Attach(new ProcessStartInfo(), (_, _) => Task.FromResult(true));
        var packet = new TouchDiagnostics(DateTimeOffset.UtcNow, true, "Old", [], "", "", "", false, []);
        await client.WriteAsync(System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(packet) + "\n"), token);
        try { Assert.Equal(0, await client.ReadAsync(new byte[1], token)); }
        catch (IOException) { /* The previous session was closed. */ }
        Assert.Equal(0, Volatile.Read(ref presented));
    }

    [Fact]
    public void DiagnosticsStaySingleLineAndBounded()
    {
        var buffer = new ReaderDiagnosticBuffer();
        buffer.Append("reader", "one\r\ntwo" + new string('x', 8000));
        var value = buffer.Snapshot();
        Assert.DoesNotContain("\r", value);
        Assert.DoesNotContain("\n", value);
        Assert.InRange(value.Length, 1, 1050);
    }

    [Fact]
    public void InconsistentPracticeAndInvalidRevisionsAreRejected()
    {
        Assert.False(ReaderConfigurationProtocol.TryReadModes(
            $"PADX-READER/1 MODES {Guid.Empty:N} 0 PRACTICE", out _, out _, out _));
        Assert.False(ReaderConfigurationProtocol.IsRevision(new string('g', 64)));
        Assert.False(ReaderConfigurationProtocol.IsRevision(new string('A', 63)));
    }

    private sealed class Immediate : IUiDispatcher
    {
        public void Post(Action action) => action();
        public Task InvokeAsync(Action action, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            action();
            return Task.CompletedTask;
        }
    }
}
