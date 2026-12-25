namespace PadX.Core.Configuration;

/// <summary>Selects one profile from validated version 2 settings.</summary>
public static class ApplicationProfileResolver
{
    public static ProfileConfiguration Resolve(PadXConfiguration configuration, string? executable)
    {
        if (!string.IsNullOrWhiteSpace(executable))
        {
            foreach (var profile in configuration.ApplicationProfiles)
            {
                if (profile.Enabled && profile.ApplicationRules.Any(rule =>
                    string.Equals(rule.ProcessName, executable, StringComparison.OrdinalIgnoreCase)))
                    return profile;
            }
        }
        return configuration.DefaultProfile;
    }
}
