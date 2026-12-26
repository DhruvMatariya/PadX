using System.Diagnostics;
using PadX.Core.Configuration;

namespace PadX.App.Services;

internal sealed class ReaderChildProcess : IReaderChild, IReaderRuntimeInfo, IReaderConfigurationChannel
{
    private readonly Process process;
    private readonly IDisposable? touchPipe;
    private readonly IDisposable? clipboard;
    private readonly ReaderDiagnosticBuffer diagnostics;
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string? lastError;
    private string? loadedRevision;
    private string? pauseReason;
    private PendingReload? pending;
    private sealed record PendingReload(Guid Id, string Revision, TaskCompletionSource<string> Reply);
    public Task Ready => ready.Task;
    public Task<int> Exit { get; }
    public string? LastError => Volatile.Read(ref lastError);
    public string? LoadedRevision => Volatile.Read(ref loadedRevision);
    public string? PauseReason => Volatile.Read(ref pauseReason);
    public event Action? RuntimeChanged;

    public ReaderChildProcess(string executable, ReaderDiagnosticBuffer diagnostics, TouchMonitor? monitor = null)
    {
        this.diagnostics = diagnostics;
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = Path.GetDirectoryName(executable)!,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        start.ArgumentList.Add("desktop-control-v1");
        try { touchPipe = monitor?.Attach(start); }
        catch (Exception error) { diagnostics.Append("desktop", "Touch diagnostics unavailable. " + error.Message); }
#if WINDOWS
        clipboard = new WindowsClipboardHost(start);
#else
        clipboard = null;
#endif
        try { process = Process.Start(start) ?? throw new InvalidOperationException("Could not launch PadX Reader."); }
        catch { clipboard?.Dispose(); touchPipe?.Dispose(); throw; }
        diagnostics.Append("desktop", $"Started Reader PID {process.Id}.");
        Exit = ObserveAsync();
    }

    private async Task<int> ObserveAsync()
    {
        var output = DrainAsync(process.StandardOutput, line =>
        {
            if (line == "PADX-READER/1 READY")
                ready.TrySetResult();
            const string config = "PADX-READER/1 CONFIG ";
            const string pause = "PADX-READER/1 PAUSE ";
            if (ReaderConfigurationProtocol.TryReadReply(line, out var id, out var revision, out var code))
            {
                if (Volatile.Read(ref pending) is { } request && request.Id == id && request.Revision == revision)
                {
                    if (code == "OK")
                        Volatile.Write(ref loadedRevision, revision);
                    request.Reply.TrySetResult(code);
                }
            }
            else if (line.StartsWith(config, StringComparison.Ordinal))
            {
                Volatile.Write(ref loadedRevision, line[config.Length..]);
                RuntimeChanged?.Invoke();
            }
            else if (line.StartsWith(pause, StringComparison.Ordinal))
            {
                Volatile.Write(ref pauseReason, line[pause.Length..] switch
                {
                    "FULLSCREEN" => "Paused for fullscreen. A gesture already in progress can finish.",
                    "MANUAL" => "Paused at launch.",
                    "PRACTICE" => "Practice mode. Gestures cannot change hardware levels.",
                    "UNAVAILABLE" => "Fullscreen detection is unavailable.",
                    _ => null
                });
                RuntimeChanged?.Invoke();
            }
            diagnostics.Append("reader", line);
        });
        var errors = DrainAsync(process.StandardError, line =>
        {
            Volatile.Write(ref lastError, line);
            diagnostics.Append("reader error", line);
            Trace.TraceWarning("PadX.Reader: {0}", line);
        });
        await process.WaitForExitAsync().ConfigureAwait(false);
        await Task.WhenAll(output, errors).ConfigureAwait(false);
        return process.ExitCode;
    }

    public async Task<string> ReloadAsync(string revision, CancellationToken cancellationToken)
    {
        var request = new PendingReload(Guid.NewGuid(), revision,
            new(TaskCreationOptions.RunContinuationsAsynchronously));
        if (Interlocked.CompareExchange(ref pending, request, null) is not null)
            throw new InvalidOperationException("Reader already has a pending configuration request.");
        try
        {
            await process.StandardInput.WriteLineAsync(ReaderConfigurationProtocol.Reload(request.Id, revision).AsMemory(),
                cancellationToken).ConfigureAwait(false);
            await process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
            var completed = await Task.WhenAny(request.Reply.Task, Exit).WaitAsync(cancellationToken).ConfigureAwait(false);
            if (completed == Exit)
                throw new IOException("Reader exited before acknowledging the configuration.");
            return await request.Reply.Task.ConfigureAwait(false);
        }
        finally { Interlocked.CompareExchange(ref pending, null, request); }
    }

    private static async Task DrainAsync(StreamReader stream, Action<string> accept)
    {
        while (await stream.ReadLineAsync().ConfigureAwait(false) is { } line)
            accept(line);
    }

    public void RequestStop() => process.StandardInput.Close();

    public void Kill()
    {
        try { process.Kill(); }
        catch (InvalidOperationException) when (process.HasExited) { }
    }

    public void Dispose()
    {
        touchPipe?.Dispose();
        clipboard?.Dispose();
        process.Dispose();
    }
}
