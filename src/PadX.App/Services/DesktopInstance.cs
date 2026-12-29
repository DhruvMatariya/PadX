namespace PadX.App.Services;

internal static class InstanceGate
{
    public static bool Enter(Func<bool> acquire, Action activate)
    {
        try
        {
            if (acquire()) return true;
        }
        catch (AbandonedMutexException) { return true; }
        activate();
        return false;
    }
}

#if WINDOWS
// Ownership stays on the WPF dispatcher thread through OnExit. An early activation
// remains signalled until the owner finishes initializing the shell.
internal sealed class DesktopInstance : IDisposable
{
    private static readonly NamedWaitHandleOptions Scope = new() { CurrentUserOnly = true, CurrentSessionOnly = true };
    private readonly EventWaitHandle activation = new(false, EventResetMode.AutoReset, "PadX.Desktop.Activate", Scope);
    private readonly Mutex mutex = new(false, "PadX.Desktop.Owner", Scope);
    private RegisteredWaitHandle? wait;
    private bool owns;

    public bool Enter() => owns = InstanceGate.Enter(() => mutex.WaitOne(0), () => activation.Set());

    public void Listen(IUiDispatcher dispatcher, Action restore) =>
        wait = ThreadPool.RegisterWaitForSingleObject(activation, (_, _) => dispatcher.Post(restore),
            null, Timeout.Infinite, false);

    public void Dispose()
    {
        wait?.Unregister(null);
        if (owns) mutex.ReleaseMutex();
        mutex.Dispose();
        activation.Dispose();
    }
}
#endif
