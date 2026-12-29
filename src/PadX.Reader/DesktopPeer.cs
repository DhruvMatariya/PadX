#if WINDOWS
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

internal static class DesktopPeer
{
    public static NamedPipeClientStream Create(string name) => new(".", name, PipeDirection.InOut,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, TokenImpersonationLevel.Identification);

    public static void Verify(NamedPipeClientStream pipe)
    {
        if (int.TryParse(Environment.GetEnvironmentVariable("PADX_DESKTOP_PID"), out int expected) &&
            long.TryParse(Environment.GetEnvironmentVariable("PADX_DESKTOP_CREATED"), out long created) &&
            GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var id) && expected > 0 && id == expected)
        {
            using var desktop = Process.GetProcessById(expected);
            using var reader = Process.GetCurrentProcess();
            if (desktop.StartTime.ToUniversalTime().Ticks == created && desktop.SessionId == reader.SessionId &&
                !desktop.HasExited)
                return;
        }
        throw new IOException("Could not verify the PadX desktop connection. Restart PadX.");
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint id);
}
#endif
