namespace PadX.App.Services;

internal static class InstanceGate
{
    internal static string ActivationName(string root, Guid build)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)).ToUpperInvariant();
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(path));
        return $"PadX.Desktop.Activate.{build:N}.{Convert.ToHexString(hash)}";
    }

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
    private readonly string name = InstanceGate.ActivationName(AppContext.BaseDirectory,
        typeof(DesktopInstance).Module.ModuleVersionId);
    private EventWaitHandle? activation;
    private readonly Mutex mutex = new(false, "PadX.Desktop.Owner", Scope);
    private RegisteredWaitHandle? wait;
    private RegisteredWaitHandle? shutdownWait;
    private EventWaitHandle? shutdown;
    private bool owns;

    public bool Enter()
    {
        // Keep the original mutex across upgrades. Only the owner creates its activation channel.
        owns = InstanceGate.Enter(() => mutex.WaitOne(0), () =>
        {
            if (!EventWaitHandle.TryOpenExisting(name, Scope, out var existing))
                throw new InvalidOperationException("Another PadX copy is starting or running from a different folder or build. Exit it from the tray and retry.");
            using (existing) existing.Set();
        });
        if (owns)
            activation = new(false, EventResetMode.AutoReset, name, Scope);
        return owns;
    }

    public void Listen(IUiDispatcher dispatcher, Action restore, Action close)
    {
        var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "PadX");
        if (string.Equals(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), installed,
                StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(installed, ".padx-release")))
        {
            shutdown = new(false, EventResetMode.AutoReset, "PadX.Desktop.MaintenanceExit", Scope);
            shutdownWait = ThreadPool.RegisterWaitForSingleObject(shutdown, (_, _) => dispatcher.Post(close),
                null, Timeout.Infinite, false);
        }
        wait = ThreadPool.RegisterWaitForSingleObject(activation!, (_, _) => dispatcher.Post(restore),
            null, Timeout.Infinite, false);
    }

    public void Dispose()
    {
        shutdownWait?.Unregister(null);
        shutdown?.Dispose();
        wait?.Unregister(null);
        if (owns) mutex.ReleaseMutex();
        mutex.Dispose();
        activation?.Dispose();
    }
}
#endif
