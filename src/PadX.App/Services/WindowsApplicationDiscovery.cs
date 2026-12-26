#if WINDOWS
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace PadX.App.Services;

internal sealed class WindowsApplicationDiscovery : IApplicationDiscovery
{
    public Task<IReadOnlyList<DiscoveredApplication>> DiscoverAsync(CancellationToken token) =>
        Task.Run(() =>
        {
            var candidates = new List<ApplicationCandidate>();
            ApplicationCatalog.AddShortcuts(candidates, Environment.GetFolderPath(Environment.SpecialFolder.Programs), "User Start Menu", token);
            ApplicationCatalog.AddShortcuts(candidates, Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "Start Menu", token);
            foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                AddRegistrations(root, "App Paths", false);
                AddRegistrations(root, "Uninstall", true);
            }

            object? shell = null;
            try
            {
                return ApplicationCatalog.Collect(candidates, Resolve, ReadIcon, token, ReadName);
            }
            finally
            {
                if (shell != null)
                    Marshal.FinalReleaseComObject(shell);
            }

            string? Resolve(ApplicationCandidate item)
            {
                if (!item.Path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                    return ExistingExecutable(item.Path);
                if (Type.GetTypeFromProgID("WScript.Shell") is not { } type || !File.Exists(item.Path))
                    return null;
                shell ??= Activator.CreateInstance(type);
                if (shell == null)
                    return null;
                // Read only the shortcut target. Never invoke Run, Exec, or Save.
                dynamic shortcut = ((dynamic)shell).CreateShortcut(item.Path);
                try { return ExistingExecutable((string)shortcut.TargetPath); }
                finally { Marshal.FinalReleaseComObject(shortcut); }
            }

            void AddRegistrations(RegistryKey root, string branch, bool uninstall)
            {
                try
                {
                    using var parent = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\" + branch);
                    if (parent == null)
                        return;
                    foreach (var key in parent.GetSubKeyNames())
                    {
                        token.ThrowIfCancellationRequested();
                        try
                        {
                            using var entry = parent.OpenSubKey(key);
                            if (entry?.GetValue(uninstall ? "DisplayIcon" : null) is not string raw)
                                continue;
                            var comma = raw.LastIndexOf(',');
                            if (uninstall && comma >= 0 && int.TryParse(raw.AsSpan(comma + 1), out _))
                                raw = raw[..comma];
                            var path = raw.Trim().Trim('"');
                            if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                                continue;
                            candidates.Add(new(path, uninstall ? "Installed apps" : "App Paths",
                                entry.GetValue("DisplayName") as string));
                        }
                        catch (Exception error) when (ApplicationCatalog.IsUnavailable(error)) { }
                    }
                }
                catch (Exception error) when (ApplicationCatalog.IsUnavailable(error)) { }
            }
        }, token);

    public DiscoveredApplication? Browse()
    {
        var dialog = new OpenFileDialog { Title = "Choose an application", Filter = "Applications (*.exe)|*.exe", CheckFileExists = true };
        if (dialog.ShowDialog() != true)
            return null;
        using var stream = File.OpenRead(dialog.FileName);
        using var image = new PEReader(stream);
        if (image.PEHeaders.PEHeader == null || image.PEHeaders.IsDll)
            throw new IOException("Select a Windows application executable.");
        return ApplicationCatalog.Collect([new(dialog.FileName, "Browse")], item => ExistingExecutable(item.Path),
            ReadIcon, CancellationToken.None).SingleOrDefault() ??
            throw new IOException("Choose an accessible local Windows executable (.exe).");
    }

    private static string? ExistingExecutable(string path)
    {
        path = Environment.ExpandEnvironmentVariables(path);
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") ||
            !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            return null;
        var name = Path.GetFileNameWithoutExtension(path);
        return name.StartsWith("unins", StringComparison.OrdinalIgnoreCase) ? null : path;
    }

    private static string? ReadName(string path) => FileVersionInfo.GetVersionInfo(path).FileDescription;

    private static object? ReadIcon(string path)
    {
        if (ExtractIconExW(path, 0, out var handle, 0, 1) != 1 || handle == 0)
            return null;
        try
        {
            var icon = Imaging.CreateBitmapSourceFromHIcon(handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            icon.Freeze();
            return icon;
        }
        finally { DestroyIcon(handle); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint ExtractIconExW(string file, int index, out nint large, nint small, uint count);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(nint handle);
}
#endif
