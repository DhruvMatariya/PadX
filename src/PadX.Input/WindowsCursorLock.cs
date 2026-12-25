using System.ComponentModel;
using System.Runtime.InteropServices;
using PadX.Core;

namespace PadX.Input;

/// <summary>Owns desktop-wide movement-only mouse hooks, one temporary lease per slide.</summary>
public sealed class WindowsCursorLock(Action<string> diagnostic) : ICursorLock, IAsyncDisposable
{
    private readonly object gate = new();
    private readonly HashSet<Lease> leases = [];
    private bool disposed;

    public ICursorLockLease Acquire(long expiresAt)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            foreach (var previous in leases)
                previous.Release("superseded");

            var lease = new Lease(expiresAt, diagnostic, Remove);
            leases.Add(lease);
            try { lease.Start(); }
            catch
            {
                leases.Remove(lease);
                throw;
            }
            return lease;
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task[] completions;
        lock (gate)
        {
            disposed = true;
            completions = leases.Select(lease =>
            {
                lease.Release("shutdown");
                return lease.Completion;
            }).ToArray();
        }
        await Task.WhenAll(completions).ConfigureAwait(false);
    }

    private void Remove(Lease lease)
    {
        lock (gate)
            leases.Remove(lease);
    }

    private sealed class Lease(long initialDeadline, Action<string> diagnostic, Action<Lease> finished) : ICursorLockLease
    {
        private const int LowLevelMouse = 14;
        private const nuint MouseMove = 0x0200;
        private const uint Wake = 0x8001;
        private const int HardLimitMilliseconds = 5000;
        private readonly TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly long hardDeadline = Environment.TickCount64 + HardLimitMilliseconds;
        private long inputDeadline = initialDeadline;
        private uint threadId;
        private string? releaseReason;

        public Task Completion => completion.Task;

        public void Start() => new Thread(Run)
        {
            IsBackground = true,
            Name = "PadX cursor lock"
        }.Start();

        public void Renew(long expiresAt)
        {
            var now = Environment.TickCount64;
            if (Volatile.Read(ref releaseReason) is null && now < Volatile.Read(ref inputDeadline) && now < hardDeadline)
                Volatile.Write(ref inputDeadline, expiresAt);
        }

        public void Release(string reason)
        {
            if (Interlocked.CompareExchange(ref releaseReason, reason, null) is null)
            {
                var owner = Volatile.Read(ref threadId);
                if (owner != 0)
                    PostThreadMessageW(owner, Wake, 0, 0);
            }
        }

        private bool IsLive(long now) =>
            Volatile.Read(ref releaseReason) is null && now < Volatile.Read(ref inputDeadline) && now < hardDeadline;

        private nint OnMouse(int code, nuint message, nint data)
        {
            if (code == 0 && message == MouseMove && IsLive(Environment.TickCount64))
                return 1;
            return CallNextHookEx(0, code, message, data);
        }

        private void Run()
        {
            nint hook = 0;
            nuint timer = 0;
            HookProcedure callback = OnMouse;
            try
            {
                // A thread message queue must exist before another thread can wake it or Win32 can call its hook.
                PeekMessageW(out _, 0, 0, 0, 0);
                Volatile.Write(ref threadId, GetCurrentThreadId());
                if (!IsLive(Environment.TickCount64))
                    return;

                timer = SetTimer(0, 0, 25, 0);
                if (timer == 0)
                    throw Win32Failure("SetTimer");

                var module = GetModuleHandleW(0);
                if (module == 0)
                    throw Win32Failure("GetModuleHandleW");

                hook = SetWindowsHookExW(LowLevelMouse, callback, module, 0);
                if (hook == 0)
                    throw Win32Failure("SetWindowsHookExW");

                if (IsLive(Environment.TickCount64))
                    Log("Cursor lock acquired (mouse movement only).");

                while (IsLive(Environment.TickCount64))
                {
                    var result = GetMessageW(out _, 0, 0, 0);
                    if (result < 0)
                        throw Win32Failure("GetMessageW");
                    if (result == 0 && Volatile.Read(ref releaseReason) is null)
                        throw new InvalidOperationException("The mouse hook message loop exited.");
                    if (result == 0)
                        break;
                }
            }
            catch (Exception ex)
            {
                var operation = hook == 0 ? "installation failed" : "terminated unexpectedly";
                Release(operation);
                Log($"Cursor lock {operation}: {ex.Message}");
            }
            finally
            {
                var now = Environment.TickCount64;
                Release(now >= hardDeadline ? "five-second safety limit" :
                    now >= Volatile.Read(ref inputDeadline) ? "stale input (heartbeat expired)" : "hook thread ended");
                Volatile.Write(ref threadId, 0);
                try
                {
                    if (hook != 0)
                    {
                        if (!UnhookWindowsHookEx(hook))
                            Log($"Cursor hook removal returned Win32 error {Marshal.GetLastPInvokeError()}. Movement is enabled.");
                        Log($"Cursor lock released: {Volatile.Read(ref releaseReason)}.");
                    }
                }
                finally
                {
                    if (timer != 0)
                        KillTimer(0, timer);
                    GC.KeepAlive(callback);
                    finished(this);
                    completion.TrySetResult();
                }
            }
        }

        private void Log(string message)
        {
            // Console output can block. Never run it on the hook thread or inside the callback.
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { diagnostic(message); }
                catch (Exception) { /* Logging must never extend cursor suppression. */ }
            });
        }

        private static Win32Exception Win32Failure(string operation)
        {
            var error = Marshal.GetLastPInvokeError();
            return new Win32Exception(error, $"{operation} failed ({error}): {new Win32Exception(error).Message}");
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint HookProcedure(int code, nuint message, nint data);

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

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern nint SetWindowsHookExW(int hookType, HookProcedure callback, nint module, uint thread);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(nint hook);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint CallNextHookEx(nint hook, int code, nuint message, nint data);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekMessageW(out Message message, nint window, uint min, uint max, uint remove);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern int GetMessageW(out Message message, nint window, uint min, uint max);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostThreadMessageW(uint thread, uint message, nuint wParam, nint lParam);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern nuint SetTimer(nint window, nuint id, uint milliseconds, nint callback);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool KillTimer(nint window, nuint id);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern nint GetModuleHandleW(nint moduleName);
}
