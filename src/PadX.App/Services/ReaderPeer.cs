using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PadX.App.Services;

// The pipe can connect before Process.Start returns. Never read a request before binding the child.
internal sealed class ReaderPeer
{
    private readonly TaskCompletionSource<Process> child = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int revoked;
    public void Bind(Process process) => child.SetResult(process);
    public void Revoke()
    {
        Interlocked.Exchange(ref revoked, 1);
        child.TrySetCanceled();
    }

    public static bool Matches(int expected, int session, bool exited, uint actual, uint clientSession) =>
        !exited && expected > 0 && actual == expected && clientSession == session;

    public async Task<bool> AcceptAsync(NamedPipeServerStream pipe, CancellationToken token)
    {
        if (!OperatingSystem.IsWindows()) return false;
        var process = await child.Task.WaitAsync(token);
        if (Volatile.Read(ref revoked) != 0 ||
            !GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var id) ||
            !GetNamedPipeClientSessionId(pipe.SafePipeHandle, out var session))
            return false;
        return Matches(process.Id, process.SessionId, process.HasExited, id, session) &&
            Volatile.Read(ref revoked) == 0;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint id);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool GetNamedPipeClientSessionId(SafePipeHandle pipe, out uint session);
}
