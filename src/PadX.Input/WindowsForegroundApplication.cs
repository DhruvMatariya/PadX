using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using PadX.Core;

namespace PadX.Input;

/// <summary>Caches the foreground window owner's executable outside the touch input thread.</summary>
public sealed partial class WindowsForegroundApplication : IForegroundApplicationProvider, IAsyncDisposable
{
    private const uint ForegroundEvent = 0x0003;
    private const uint RefreshMessage = 0x8001;
    private const uint StopMessage = 0x8002;
    private const uint QueryLimitedInformation = 0x1000;
    private const uint Synchronize = 0x00100000;
    private const uint WaitTimeout = 258;
    private const int InsufficientBuffer = 122;

    private readonly Action<string> diagnostic;
    private readonly TaskCompletionSource stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Snapshot? current;
    private uint threadId;
    private int refreshPending;
    private int stopping;

    public WindowsForegroundApplication(Action<string> diagnostic)
    {
        this.diagnostic = diagnostic;
        new Thread(Run) { IsBackground = true, Name = "PadX foreground application" }.Start();
    }

    public string? GetForegroundExecutable() => GetIdentity().Executable;

    public (string? Executable, string? ApplicationId) GetIdentity()
    {
        if (Volatile.Read(ref stopping) != 0)
            return default;

        var identity = ReadForeground();
        var snapshot = Volatile.Read(ref current);
        if (snapshot is not null && snapshot.Identity == identity)
            return (snapshot.Executable, snapshot.ApplicationId);

        if (identity is not null)
            QueueRefresh();
        return default;
    }

    public ValueTask DisposeAsync()
    {
        Interlocked.Exchange(ref stopping, 1);
        Volatile.Write(ref current, null);
        var owner = Volatile.Read(ref threadId);
        if (owner != 0)
            PostThreadMessageW(owner, StopMessage, 0, 0);
        return new ValueTask(stopped.Task);
    }

    private void Run()
    {
        nint hook = 0;
        WinEventProcedure callback = OnForegroundChanged;
        var callbackHandle = GCHandle.Alloc(callback);
        try
        {
            // PostThreadMessage needs a queue on the thread that owns the hook.
            PeekMessageW(out _, 0, 0, 0, 0);
            Volatile.Write(ref threadId, GetCurrentThreadId());
            if (Volatile.Read(ref stopping) != 0)
                return;

            hook = SetWinEventHook(ForegroundEvent, ForegroundEvent, 0, callback, 0, 0, 0);
            if (hook == 0)
                Log("Foreground event registration failed. PadX will check for changes on new contacts.");
            Refresh();

            while (Volatile.Read(ref stopping) == 0)
            {
                var result = GetMessageW(out var message, 0, 0, 0);
                if (result < 0)
                    throw new InvalidOperationException($"GetMessageW failed with Win32 error {Marshal.GetLastPInvokeError()}.");
                if (result == 0)
                    break;
                if (message.Id == RefreshMessage)
                {
                    Interlocked.Exchange(ref refreshPending, 0);
                    Refresh();
                }
                else if (message.Id != StopMessage)
                {
                    DispatchMessageW(ref message);
                }
            }
        }
        catch (Exception ex)
        {
            Log($"Foreground detection stopped. PadX will use the default profile. {ex.Message}");
        }
        finally
        {
            Volatile.Write(ref current, null);
            Volatile.Write(ref threadId, 0);
            try
            {
                if (hook != 0)
                    UnhookWinEvent(hook);
            }
            finally
            {
                callbackHandle.Free();
                stopped.TrySetResult();
            }
        }
    }

    private void OnForegroundChanged(nint hook, uint eventType, nint window, int objectId, int childId,
        uint eventThread, uint eventTime) => QueueRefresh();

    private void QueueRefresh()
    {
        var owner = Volatile.Read(ref threadId);
        if (owner == 0 || Volatile.Read(ref stopping) != 0 || Interlocked.Exchange(ref refreshPending, 1) != 0)
            return;
        if (!PostThreadMessageW(owner, RefreshMessage, 0, 0))
            Interlocked.Exchange(ref refreshPending, 0);
    }

    private void Refresh()
    {
        if (ReadForeground() is not { } identity)
        {
            Volatile.Write(ref current, null);
            return;
        }
        if (Volatile.Read(ref current)?.Identity == identity)
            return;

        Volatile.Write(ref current, null);
        using var process = OpenProcess(QueryLimitedInformation | Synchronize, false, identity.ProcessId);
        if (process.IsInvalid)
            return;
        var executable = ReadExecutableName(process);
        var appId = ReadApplicationId(process);
        if (string.Equals(executable, "ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
        {
            // On older Windows builds the frame belongs to Windows and the actual
            // Store app owns a child window. Never match the shared host as the app.
            var child = FindWindowExW(identity.Window, 0, "Windows.UI.Core.CoreWindow", null);
            if (child == 0 || GetWindowThreadProcessId(child, out var pid) == 0 ||
                pid == 0 || pid == identity.ProcessId)
                return;
            using var hosted = OpenProcess(QueryLimitedInformation | Synchronize, false, pid);
            if (hosted.IsInvalid)
                return;
            executable = ReadExecutableName(hosted);
            appId = ReadApplicationId(hosted);
            if (FindWindowExW(identity.Window, 0, "Windows.UI.Core.CoreWindow", null) != child ||
                GetWindowThreadProcessId(child, out var owner) == 0 || owner != pid ||
                WaitForSingleObject(hosted, 0) != WaitTimeout)
                return;
        }
        if (appId == null && executable == null)
            return;

        // Check both identities after the query. Never publish a result for a window that lost focus
        // or a process that exited while the executable path was being read.
        if (ReadForeground() == identity && WaitForSingleObject(process, 0) == WaitTimeout &&
            Volatile.Read(ref stopping) == 0)
            Volatile.Write(ref current, new Snapshot(identity, executable, appId));
    }

    private static string? ReadApplicationId(SafeProcessHandle process)
    {
        var buffer = new char[256];
        var length = (uint)buffer.Length;
        if (GetApplicationUserModelId(process, ref length, buffer) == 0 && length > 1)
            return new string(buffer, 0, (int)length - 1);

        // Packaged desktop processes can have package identity but no process AUMID.
        // Resolve only an unambiguous, single-application package off the input thread.
        length = (uint)buffer.Length;
        if (GetPackageFullName(process, ref length, buffer) != 0 || length <= 1)
            return null;
        return SingleApplicationId(new string(buffer, 0, (int)length - 1));
    }

    private static string? SingleApplicationId(string packageName)
    {
        if (OpenPackageInfoByFullName(packageName, 0, out var package) != 0)
            return null;
        try
        {
            uint size = 0;
            if (GetPackageApplicationIds(package, ref size, 0, out _) != InsufficientBuffer)
                return null;
            var ids = Marshal.AllocHGlobal(checked((int)size));
            try
            {
                return GetPackageApplicationIds(package, ref size, ids, out var count) == 0 && count == 1
                    ? Marshal.PtrToStringUni(Marshal.ReadIntPtr(ids)) : null;
            }
            finally { Marshal.FreeHGlobal(ids); }
        }
        finally { ClosePackageInfo(package); }
    }

    private static ForegroundIdentity? ReadForeground()
    {
        var window = GetForegroundWindow();
        if (window == 0 || GetWindowThreadProcessId(window, out var process) == 0 || process == 0 ||
            GetForegroundWindow() != window)
            return null;
        return new(window, process);
    }

    private static unsafe string? ReadExecutableName(SafeProcessHandle process)
    {
        Span<char> path = stackalloc char[512];
        var result = ReadPath(process, path);
        if (result is null && Marshal.GetLastPInvokeError() == InsufficientBuffer)
            result = ReadPath(process, new char[32768]);

        return result is null ? null : Path.GetFileName(result);

        static string? ReadPath(SafeProcessHandle process, Span<char> buffer)
        {
            var length = (uint)buffer.Length;
            fixed (char* path = buffer)
                return QueryFullProcessImageNameW(process, 0, path, ref length) ? new string(buffer[..(int)length]) : null;
        }
    }

    private void Log(string message)
    {
        try { diagnostic(message); }
        catch (Exception) { /* Diagnostics must not stop the foreground event loop. */ }
    }

    private readonly record struct ForegroundIdentity(nint Window, uint ProcessId);
    private sealed record Snapshot(ForegroundIdentity Identity, string? Executable, string? ApplicationId);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int GetApplicationUserModelId(SafeProcessHandle process, ref uint length, [Out] char[] id);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern nint FindWindowExW(nint parent, nint after, string className, string? title);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int GetPackageFullName(SafeProcessHandle process, ref uint length, [Out] char[] name);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int OpenPackageInfoByFullName(string name, uint reserved, out nint package);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern int GetPackageApplicationIds(nint package, ref uint length, nint buffer, out uint count);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern int ClosePackageInfo(nint package);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void WinEventProcedure(nint hook, uint eventType, nint window, int objectId, int childId,
        uint eventThread, uint eventTime);

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Window;
        public uint Id;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public int X, Y;
        public uint Private;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SetWinEventHook(uint minimum, uint maximum, nint module, WinEventProcedure callback,
        uint process, uint thread, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWinEvent(nint hook);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(nint window, out uint process);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekMessageW(out Message message, nint window, uint min, uint max, uint remove);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern int GetMessageW(out Message message, nint window, uint min, uint max);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint DispatchMessageW(ref Message message);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostThreadMessageW(uint thread, uint message, nuint wParam, nint lParam);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint process);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern unsafe bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, char* path, ref uint size);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint WaitForSingleObject(SafeProcessHandle process, uint milliseconds);
}
