using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace PadX.Setup;

internal static class Program
{
    private static readonly Assembly Assembly = typeof(Program).Assembly;
    private static readonly bool Removing = Assembly.GetName().Name == "PadX-Uninstall";
    private static readonly NamedWaitHandleOptions Scope = new() { CurrentUserOnly = true, CurrentSessionOnly = true };

    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        try
        {
            if (!Environment.Is64BitOperatingSystem || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
                throw new PlatformNotSupportedException("PadX requires Windows x64 build 19041 or newer.");
            var root = Path.Combine(Integration.Folder(Environment.SpecialFolder.LocalApplicationData), "Programs", "PadX");
            if (Removing && string.Equals(Environment.ProcessPath, Path.Combine(root, ReleaseTree.Removal),
                    StringComparison.OrdinalIgnoreCase))
            {
                // Run outside the tree so Windows can remove the installed executable.
                var copy = Path.Combine(Directory.CreateTempSubdirectory("PadX-").FullName, ReleaseTree.Removal);
                File.Copy(Environment.ProcessPath!, copy);
                Process.Start(new ProcessStartInfo(copy) { WorkingDirectory = Path.GetDirectoryName(copy)! })!.Dispose();
                return;
            }
            using var setup = new Mutex(false, "PadX.Setup", new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = false });
            if (!Acquire(setup, 0)) throw new IOException("Another PadX maintenance operation is running.");
            try { ShowWizard(root); }
            finally { setup.ReleaseMutex(); }
        }
        catch (Exception error) { Report(error); }
    }

    private static bool Acquire(Mutex mutex, int timeout)
    {
        try { return mutex.WaitOne(timeout); }
        catch (AbandonedMutexException) { return true; }
    }

    private static void Report(Exception error) =>
        MessageBox.Show(error.Message, "PadX maintenance", MessageBoxButtons.OK, MessageBoxIcon.Error);

    private static void ShowWizard(string root)
    {
        using var wizard = new SetupWizard(root, Removing, Integration.Read("Desktop") == "1",
            (desktop, progress) => Maintain(root, desktop, progress),
            () => Process.Start(new ProcessStartInfo(Path.Combine(root, ReleaseTree.Desktop))
            {
                WorkingDirectory = root,
                UseShellExecute = false
            })?.Dispose());
        Application.Run(wizard);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, FileShare share,
        nint security, FileMode mode, uint flags, nint template);

    private static void WaitForRelease(string path, Action<int, string> progress)
    {
        // The desktop mutex can be released before Windows unmaps the Reader executable.
        var elapsed = Stopwatch.StartNew();
        bool reported = false;
        while (true)
        {
            // Verify write and delete access without excluding compatible read-only scanners.
            // OPEN_EXISTING with no delete-on-close flag leaves the verified file untouched.
            const uint genericWrite = 0x40000000, deleteAccess = 0x10000;
            using var probe = CreateFile(path, genericWrite | deleteAccess,
                FileShare.Read | FileShare.Delete, 0, FileMode.Open, 0, 0);
            if (!probe.IsInvalid) return;
            int error = Marshal.GetLastWin32Error();
            var name = Path.GetFileName(path);
            if (error is not (32 or 33))
                throw new System.ComponentModel.Win32Exception(error);
            if (elapsed.Elapsed >= TimeSpan.FromSeconds(15))
                throw new IOException($"{name} is still in use. Close PadX and retry when Windows releases the file.");
            if (!reported)
            {
                progress(10, $"Waiting for Windows to release {name}…");
                reported = true;
            }
            Thread.Sleep(100);
        }
    }

    private static void Maintain(string root, bool desktop, Action<int, string> progress)
    {
        var parent = Path.GetDirectoryName(root)!;
        Directory.CreateDirectory(parent);
        ReleaseTree.RejectLink(parent);
        Integration.ValidateRegistration(root);
        var old = Integration.Read("Receipt");
        var previous = root + ".previous";
        if (Directory.Exists(previous) || File.Exists(previous))
            throw new IOException($"A previous operation left {previous}. Follow the recovery guide before retrying.");
        if (Removing && (old == null || !Directory.Exists(root)))
            throw new IOException("No managed PadX installation found. Reinstall before removing.");
        progress(5, "Closing the installed desktop and waiting for Reader shutdown…");
        using var owner = new Mutex(false, "PadX.Desktop.Owner", Scope);
        if (!Acquire(owner, 0))
        {
            if (EventWaitHandle.TryOpenExisting("PadX.Desktop.MaintenanceExit", Scope, out var close))
                using (close) close.Set();
            if (!Acquire(owner, 45000))
                throw new IOException("Exit all PadX copies from the tray, including portable copies, and retry.");
        }
        try
        {
            progress(10, "Checking the installed files…");
            if (Directory.Exists(root))
            {
                ReleaseTree.Verify(root, old);
                foreach (var file in new[] { ReleaseTree.Desktop, Path.Combine("reader", "PadX.Reader.exe") })
                {
                    var path = Path.Combine(root, file);
                    if (!File.Exists(path)) continue;
                    WaitForRelease(path, progress);
                }
            }
            string? stage = null, receipt = null;
            if (!Removing)
            {
                stage = root + ".staging-" + Guid.NewGuid().ToString("N");
                Directory.CreateDirectory(stage);
                using var payload = Assembly.GetManifestResourceStream("portable.zip")!;
                if (Convert.ToHexString(SHA256.HashData(payload)) !=
                    Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "PayloadHash").Value)
                    throw new IOException("The PadX payload is damaged. Download setup again.");
                payload.Position = 0;
                using var zip = new ZipArchive(payload);
                int index = 0;
                foreach (var entry in zip.Entries)
                {
                    var path = Path.GetFullPath(entry.FullName, stage);
                    if (!path.StartsWith(stage + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Invalid release path.");
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    entry.ExtractToFile(path);
                    if (++index % 20 == 0) progress(15 + 60 * index / zip.Entries.Count, "Installing " + entry.FullName);
                }
                using (var source = Assembly.GetManifestResourceStream(ReleaseTree.Removal)!)
                using (var output = new FileStream(Path.Combine(stage, ReleaseTree.Removal), FileMode.CreateNew))
                    source.CopyTo(output);
                progress(78, "Checking the staged release…");
                receipt = ReleaseTree.Seal(stage);
            }
            progress(85, Removing ? "Preparing to remove PadX…" : "Preparing the installation folder…");
            ReleaseTree.Swap(root, stage, previous, () =>
            {
                progress(90, Removing ? "Removing shortcuts and Windows registration…" : "Setting up shortcuts and Windows registration…");
                new Integration(root).Apply(receipt, desktop);
            }, () => progress(85, "Waiting for Windows to release the PadX folder…"));
            progress(95, Removing ? "Removing PadX application files…" : "Removing previous application files…");
            if (old != null && Directory.Exists(previous))
                ReleaseTree.Remove(previous, old);
            progress(100, "Complete");
        }
        finally { owner.ReleaseMutex(); }
    }
}
