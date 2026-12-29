using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;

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
        var action = Removing ? "Uninstall" : Integration.Read("Receipt") == null ? "Install" : "Upgrade";
        using var form = new Form { Text = "PadX   •   " + action, ClientSize = new(530, 260),
            StartPosition = FormStartPosition.CenterScreen, FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false, AutoScaleMode = AutoScaleMode.Dpi };
        var heading = new Label { Text = action + " PadX", Left = 22, Top = 18, Width = 480, Height = 36,
            Font = new Font("Segoe UI", 15) };
        var info = new Label { Left = 24, Top = 62, Width = 480, Height = 82,
            Text = $"For this Windows account only\n{root}\n\nSave your edits first. PadX will close. Your settings and presets will be kept." };
        var shortcut = new CheckBox { Text = "Create a desktop shortcut", Left = 24, Top = 146,
            Width = 440, Visible = !Removing, Checked = Integration.Read("Desktop") == "1" };
        var progress = new ProgressBar { Left = 24, Top = 178, Width = 480, Height = 8 };
        var button = new Button { Text = action, Left = 388, Top = 204, Width = 116, Height = 34 };
        form.Controls.AddRange([heading, info, shortcut, progress, button]);
        form.FormClosing += (_, e) => e.Cancel = !button.Enabled;
        button.Click += (_, _) =>
        {
            button.Enabled = shortcut.Enabled = false;
            bool desktop = shortcut.Checked;
            var worker = new Thread(() =>
            {
                try
                {
                    Maintain(root, desktop, (percent, text) => form.Invoke(() =>
                    {
                        progress.Value = percent;
                        info.Text = text;
                    }));
                    form.Invoke(() => MessageBox.Show(form, Removing
                        ? "PadX removed. Settings and presets were kept. See the release guide for optional removal."
                        : "PadX is ready. Open it from the Start menu.", "PadX"));
                }
                catch (Exception error) { form.Invoke(() => Report(error)); }
                finally { form.Invoke(() => { button.Enabled = true; form.Close(); }); }
            });
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
        };
        Application.Run(form);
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
                    using var probe = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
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
            progress(85, "Updating shortcuts and current-user registration…");
            ReleaseTree.Swap(root, stage, previous, () => new Integration(root).Apply(receipt, desktop));
            progress(95, "Removing previous application files…");
            if (old != null && Directory.Exists(previous))
                ReleaseTree.Remove(previous, old);
            progress(100, "Complete");
        }
        finally { owner.ReleaseMutex(); }
    }
}
