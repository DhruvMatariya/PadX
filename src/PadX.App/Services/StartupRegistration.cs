namespace PadX.App.Services;

internal interface IStartupEntry
{
    string? Read();
    void Write(string? command);
}

internal sealed record StartupResult(bool Matches, string Message);

internal sealed class StartupRegistration(IStartupEntry entry, string? executable, Func<string, bool> exists)
{
    public StartupResult Check(bool enabled, bool apply = false)
    {
        try
        {
            string? command = null;
            if (enabled)
            {
                if (string.IsNullOrEmpty(executable) || !Path.IsPathFullyQualified(executable) ||
                    !Path.GetFileName(executable).Equals("PadX.App.exe", StringComparison.OrdinalIgnoreCase) || !exists(executable))
                    return new(false, "Cannot find PadX.App.exe. Launch the extracted desktop application.");
                command = $"\"{executable}\" --startup";
                if (command.Length > 260)
                    return new(false, "Startup path is too long. Move PadX to a shorter path and retry.");
            }
            if (!string.Equals(entry.Read(), command, StringComparison.OrdinalIgnoreCase))
            {
                if (apply)
                    entry.Write(command);
                if (!apply || !string.Equals(entry.Read(), command, StringComparison.OrdinalIgnoreCase))
                    return new(false, "Windows registration differs from your saved preference. Repair it from this copy of PadX.");
            }
            return new(true, enabled ? "Registered to open in the tray at sign-in." : "Sign-in startup is off.");
        }
        catch (Exception error)
        {
            return new(false, "Could not verify Windows startup. " + error.Message);
        }
    }
}

#if WINDOWS
internal sealed class WindowsStartupEntry : IStartupEntry
{
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public string? Read()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Run);
        return key?.GetValue("PadX", null, Microsoft.Win32.RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString();
    }

    public void Write(string? command)
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Run);
        if (command == null)
            key.DeleteValue("PadX", false);
        else
            key.SetValue("PadX", command, Microsoft.Win32.RegistryValueKind.String);
    }
}
#endif
