namespace PadX.Core.Configuration;

/// <summary>Selects one profile from validated version 2 settings.</summary>
public static class ApplicationProfileResolver
{
    public static ProfileConfiguration Resolve(PadXConfiguration configuration, string? executable, string? applicationId = null)
    {
        if (!string.IsNullOrWhiteSpace(executable) || applicationId != null)
        {
            foreach (var profile in configuration.ApplicationProfiles)
            {
                if (profile.Enabled && profile.ApplicationRules.Any(rule =>
                    rule.ApplicationId is { } id ? string.Equals(id, applicationId, StringComparison.OrdinalIgnoreCase) :
                    executable != null && string.Equals(rule.ProcessName, executable, StringComparison.OrdinalIgnoreCase)))
                    return profile;
            }
        }
        return configuration.DefaultProfile;
    }
}
