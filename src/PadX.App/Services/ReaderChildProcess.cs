using System.Diagnostics;
using PadX.Core;
using PadX.Core.Configuration;

namespace PadX.App.Services;

internal sealed class ReaderChildProcess : IReaderChild, IReaderRuntimeInfo, IReaderConfigurationChannel, IReaderPauseChannel
{
    private readonly ReaderPeer peer = new();
    private readonly Process process;
    private readonly IDisposable? touchPipe;
    private readonly IDisposable? clipboard;
    private readonly ReaderDiagnosticBuffer diagnostics;
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string? lastError;
    private string? loadedRevision;
    private string? pauseReason;
    private PendingCommand? pending;
    public bool ManuallyPaused { get; private set; }
    public bool PracticeMode { get; private set; }
    private sealed record PendingCommand(Guid Id, string Revision, TaskCompletionSource<string> Reply);
    public Task Ready => ready.Task;
    public Task<int> Exit { get; }
    public string? LastError => Volatile.Read(ref lastError);
    public string? LoadedRevision => Volatile.Read(ref loadedRevision);
    public string? PauseReason => Volatile.Read(ref pauseReason);
    public event Action? RuntimeChanged;

    public ReaderChildProcess(string executable, ReaderDiagnosticBuffer diagnostics, TouchMonitor? monitor = null, bool paused = false)
    {
        this.diagnostics = diagnostics;
        VerifyBundle(AppContext.BaseDirectory, executable);
        VerifyReaderAssembly(Path.ChangeExtension(executable, ".dll"));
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
        if (paused)
            start.ArgumentList.Add("--paused");
        using var desktop = Process.GetCurrentProcess();
        start.Environment["PADX_DESKTOP_PID"] = desktop.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        start.Environment["PADX_DESKTOP_CREATED"] = desktop.StartTime.ToUniversalTime().Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
        start.Environment.Remove("PADX_TOUCH_PIPE");
        start.Environment.Remove("PADX_CLIPBOARD_PIPE");
        try { touchPipe = monitor?.Attach(start, peer.AcceptAsync); }
        catch (Exception error) { diagnostics.Append("desktop", "Touch diagnostics unavailable. " + error.Message); }
        try
        {
#if WINDOWS
            clipboard = new WindowsClipboardHost(start, peer);
#else
            clipboard = null;
#endif
            process = Process.Start(start) ?? throw new InvalidOperationException("Could not launch PadX Reader.");
            peer.Bind(process);
        }
        catch (Exception error)
        {
            peer.Revoke();
            clipboard?.Dispose();
            touchPipe?.Dispose();
            throw new InvalidOperationException("Reader launch failed. Check permissions and extract the complete PadX bundle again.", error);
        }
        diagnostics.Append("desktop", $"Started Reader PID {process.Id}.");
        Exit = ObserveAsync();
    }

    internal static void VerifyBundle(string root, string executable)
    {
        var folder = Path.Combine(root, "reader");
        if (!Path.IsPathFullyQualified(executable) ||
            !string.Equals(executable, Path.Combine(folder, "PadX.Reader.exe"), StringComparison.Ordinal) ||
            !File.Exists(executable) || File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint) ||
            File.GetAttributes(executable).HasFlag(FileAttributes.ReparsePoint) || new FileInfo(executable).Length == 0)
            throw new InvalidOperationException("Reader is missing, linked or invalid. Extract the complete PadX bundle again.");
    }

    internal static void VerifyReaderAssembly(string file)
    {
        const string message = "Incompatible or incomplete PadX Reader. Extract desktop and reader together from the same ZIP.";
        try
        {
            if (!File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))
            {
                var identity = System.Reflection.AssemblyName.GetAssemblyName(file);
                if (identity.Name == "PadX.Reader" && identity.Version == typeof(ReaderChildProcess).Assembly.GetName().Version)
                    return;
            }
        }
        catch (Exception error) when (error is IOException or BadImageFormatException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(message, error);
        }
        throw new InvalidOperationException(message);
    }

    private async Task<int> ObserveAsync()
    {
        var output = DrainAsync(process.StandardOutput, line =>
        {
            if (line == "PADX-READER/1 READY" && LoadedRevision != null)
                ready.TrySetResult();
            const string config = "PADX-READER/1 CONFIG ";
            if (ReaderConfigurationProtocol.TryReadReply(line, out var id, out var revision, out var code))
            {
                if (Volatile.Read(ref pending) is { } request && request.Id == id && request.Revision == revision)
                {
                    if (code == "OK")
                        Volatile.Write(ref loadedRevision, revision);
                    request.Reply.TrySetResult(code);
                }
            }
            else if (ReaderConfigurationProtocol.TryReadModes(line, out var requestId, out var practice, out var reason))
            {
                if (requestId != Guid.Empty && (Volatile.Read(ref pending) is not { Revision: "", Id: var expected } ||
                    expected != requestId))
                    return;
                ManuallyPaused = reason == "MANUAL";
                PracticeMode = practice;
                Volatile.Write(ref pauseReason, reason switch
                {
                    "MANUAL" => "Gestures paused manually.",
                    "UNAVAILABLE" => "Fullscreen detection is unavailable.",
                    "FULLSCREEN" => "Paused for fullscreen. A gesture already in progress can finish.",
                    "PRACTICE" => "Practice mode. Gestures cannot change hardware levels.",
                    _ => null
                });
                RuntimeChanged?.Invoke();
                if (Volatile.Read(ref pending) is { Revision: "" } command && command.Id == requestId)
                    command.Reply.TrySetResult("OK");
            }
            else if (LoadedRevision == null && line.StartsWith(config, StringComparison.Ordinal) &&
                ReaderConfigurationProtocol.IsRevision(line[config.Length..]))
            {
                Volatile.Write(ref loadedRevision, line[config.Length..]);
                RuntimeChanged?.Invoke();
            }
            diagnostics.Append("reader", line);
        });
        var errors = DrainAsync(process.StandardError, line =>
        {
            Volatile.Write(ref lastError, line);
            diagnostics.Append("reader error", line);
        });
        await process.WaitForExitAsync().ConfigureAwait(false);
        await Task.WhenAll(output, errors).ConfigureAwait(false);
        return process.ExitCode;
    }

    public Task<string> ReloadAsync(string revision, CancellationToken cancellationToken) =>
        SendAsync(revision, id => ReaderConfigurationProtocol.Reload(id, revision), cancellationToken);

    public Task SetPausedAsync(bool paused, CancellationToken token) =>
        SendAsync("", id => ReaderConfigurationProtocol.Pause(id, paused), token);

    private async Task<string> SendAsync(string revision, Func<Guid, string> message, CancellationToken cancellationToken)
    {
        var request = new PendingCommand(Guid.NewGuid(), revision,
            new(TaskCreationOptions.RunContinuationsAsynchronously));
        if (Interlocked.CompareExchange(ref pending, request, null) is not null)
            throw new InvalidOperationException("Reader already has a pending command.");
        try
        {
            await process.StandardInput.WriteLineAsync(message(request.Id).AsMemory(),
                cancellationToken).ConfigureAwait(false);
            await process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
            var completed = await Task.WhenAny(request.Reply.Task, Exit).WaitAsync(cancellationToken).ConfigureAwait(false);
            if (completed == Exit)
                throw new IOException("Reader exited before acknowledging the command.");
            return await request.Reply.Task.ConfigureAwait(false);
        }
        finally { Interlocked.CompareExchange(ref pending, null, request); }
    }

    private static async Task DrainAsync(StreamReader stream, Action<string> accept)
    {
        var lines = new ProtocolLines(stream, 4096);
        while (await lines.ReadAsync(CancellationToken.None, drainOverflow: true).ConfigureAwait(false) is { } line)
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
        peer.Revoke();
        touchPipe?.Dispose();
        clipboard?.Dispose();
        process.Dispose();
    }
}
