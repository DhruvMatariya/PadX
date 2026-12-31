using System.Reflection;
using Microsoft.Win32;
using PadX.App.Services;
using PadX.Core.Configuration;

namespace PadX.Setup;

internal sealed class Integration(string root)
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\PadX";
    private readonly string executable = Path.Combine(root, ReleaseTree.Desktop);
    private readonly WindowsStartupEntry startup = new();
    private readonly Stack<Action> undo = new();

    internal static string? Read(string value)
    {
        using var key = Registry.CurrentUser.OpenSubKey(Key);
        return key?.GetValue(value) as string;
    }

    internal static void ValidateRegistration(string root)
    {
        using var key = Registry.CurrentUser.OpenSubKey(Key);
        if (key == null || (key.ValueCount == 0 && key.SubKeyCount == 0)) return;
        if (Read("Receipt") == null || key.SubKeyCount != 0 ||
            !string.Equals(Read("InstallLocation"), root, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Read("UninstallString"), $"\"{Path.Combine(root, ReleaseTree.Removal)}\"", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Unexpected PadX registration. Check the original installation location.");
    }

    internal static string Folder(Environment.SpecialFolder folder)
    {
        var path = Environment.GetFolderPath(folder);
        if (!Path.IsPathFullyQualified(path))
            throw new IOException($"Windows folder unavailable. Check access to {folder}.");
        return path;
    }

    private void Shortcut(Environment.SpecialFolder folder, bool desired, bool owned)
    {
        var path = Path.Combine(Folder(folder), "PadX.lnk");
        if (!desired && !owned) return;
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!)!;
        dynamic link = shell.CreateShortcut(path);
        if (File.Exists(path))
        {
            ReleaseTree.RejectLink(path);
            if (!owned || !string.Equals((string)link.TargetPath, executable, StringComparison.OrdinalIgnoreCase))
                throw new IOException($"Unrelated shortcut at {path}. Move it aside and retry.");
            if (desired) return;
            var bytes = File.ReadAllBytes(path);
            File.Delete(path);
            undo.Push(() => File.WriteAllBytes(path, bytes));
        }
        else if (desired)
        {
            link.TargetPath = executable;
            link.WorkingDirectory = root;
            link.Description = "PadX";
            link.Save();
            undo.Push(() => File.Delete(path));
        }
    }

    private void Startup(bool uninstall)
    {
        var old = startup.Read();
        if (uninstall)
        {
            if (!string.Equals(old, $"\"{executable}\" --startup", StringComparison.OrdinalIgnoreCase)) return;
        }
        else if (old != null && !(old.StartsWith('"') &&
                     old.EndsWith("\\PadX.App.exe\" --startup", StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Unexpected PadX startup value. Review your current-user Run entry before installing.");

        bool enabled = false;
        if (!uninstall)
        {
            var storage = FileConfigurationStorage.ForCurrentUser();
            var service = new ConfigurationService(storage);
            var result = service.ReadSavedAsync(storage.PrimaryPath, default).GetAwaiter().GetResult();
            if (result.Status is ConfigurationStatus.NotFound or ConfigurationStatus.InvalidConfiguration or ConfigurationStatus.InvalidJson)
                result = service.ReadSavedAsync(storage.BackupPath, default).GetAwaiter().GetResult();
            // Preserve an existing PadX registration if the preference cannot be determined.
            enabled = result.Configuration?.Global.StartWithWindows ?? (old != null);
        }
        undo.Push(() => startup.Write(old));
        var check = new StartupRegistration(startup, executable, File.Exists).Check(enabled, apply: true);
        if (!check.Matches) throw new IOException(check.Message);
    }

    internal void Apply(string? receipt, bool desktop)
    {
        bool install = receipt != null;
        bool wasInstalled = Read("Receipt") != null;
        try
        {
            Shortcut(Environment.SpecialFolder.Programs, install, wasInstalled);
            Shortcut(Environment.SpecialFolder.DesktopDirectory, install && desktop, Read("Desktop") == "1");
            Startup(!install);
            var properties = new Dictionary<string, string>
            {
                ["DisplayName"] = "PadX",
                ["DisplayVersion"] = typeof(Integration).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion,
                ["InstallLocation"] = root,
                ["DisplayIcon"] = executable,
                ["UninstallString"] = $"\"{Path.Combine(root, ReleaseTree.Removal)}\"",
                ["Desktop"] = desktop ? "1" : "0",
                ["Receipt"] = receipt ?? ""
            };
            using (var key = Registry.CurrentUser.CreateSubKey(Key))
            {
                foreach (var (name, value) in properties)
                {
                    var old = key.GetValue(name) as string;
                    undo.Push(() =>
                    {
                        using var restore = Registry.CurrentUser.CreateSubKey(Key);
                        if (old == null) restore.DeleteValue(name, false);
                        else restore.SetValue(name, old);
                    });
                    if (install) key.SetValue(name, value);
                    else key.DeleteValue(name, false);
                }
            }
            if (!install)
            {
                using var remaining = Registry.CurrentUser.OpenSubKey(Key);
                if (remaining?.ValueCount == 0) Registry.CurrentUser.DeleteSubKey(Key, false);
            }
        }
        catch
        {
            while (undo.TryPop(out var revert))
            {
                try { revert(); }
                catch (Exception error) { MessageBox.Show("Check shortcuts and Windows startup. " + error.Message); }
            }
            throw;
        }
    }
}
