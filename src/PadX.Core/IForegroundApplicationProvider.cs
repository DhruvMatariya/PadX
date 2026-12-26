namespace PadX.Core;

/// <summary>Supplies foreground application information without waiting for process queries.</summary>
public interface IForegroundApplicationProvider
{
    /// <summary>Returns the foreground executable basename, or null when it cannot be confirmed.</summary>
    string? GetForegroundExecutable();
    (string? Executable, string? ApplicationId) GetIdentity() => (GetForegroundExecutable(), null);
}
