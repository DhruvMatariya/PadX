using System.Diagnostics;

namespace PadX.App.Services;

internal sealed class ReaderChildProcess : IReaderChild
{
    private readonly Process process;
    private readonly ReaderDiagnosticBuffer diagnostics;
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string? lastError;
    public Task Ready => ready.Task;
    public Task<int> Exit { get; }
    public string? LastError => Volatile.Read(ref lastError);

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
