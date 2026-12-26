using System.Diagnostics;

namespace PadX.App.Services;

internal sealed class ReaderChildProcess : IReaderChild, IReaderRuntimeInfo
{
    private readonly Process process;
    private readonly ReaderDiagnosticBuffer diagnostics;
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string? lastError;
    private string? loadedRevision;
    private string? pauseReason;
    public Task Ready => ready.Task;
    public Task<int> Exit { get; }
    public string? LastError => Volatile.Read(ref lastError);
    public string? LoadedRevision => Volatile.Read(ref loadedRevision);
    public string? PauseReason => Volatile.Read(ref pauseReason);
    public event Action? RuntimeChanged;

    public ReaderChildProcess(string executable, ReaderDiagnosticBuffer diagnostics)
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
        process = Process.Start(start) ?? throw new InvalidOperationException("Could not launch PadX Reader.");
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
            if (line.StartsWith(config, StringComparison.Ordinal))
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

    public void Dispose() => process.Dispose();
}
