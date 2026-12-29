using System.Text.Json;
using System.Text.Json.Serialization;

namespace PadX.Core.Configuration;

/// <summary>Explicit V1 Reader configuration. Never migrates or updates the desktop store.</summary>
public static class LegacyConfiguration
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        MaxDepth = 32,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static async Task<AppConfig> ReadAsync(string path, CancellationToken token = default)
    {
        await using var file = File.OpenRead(path);
        var length = file.CanSeek ? file.Length : -1;
        if (length < 0 || length > ConfigurationService.LocalByteLimit)
            throw new InvalidDataException("Choose a regular V1 file no larger than 16 MiB.");
        var bytes = new byte[(int)length];
        await file.ReadExactlyAsync(bytes, token);
        if (file.ReadByte() != -1) throw new IOException("V1 file changed while reading.");
        var offset = bytes.AsSpan().StartsWith(new byte[] { 239, 187, 191 }) ? 3 : 0;
        if (ConfigurationJson.HasComputedFields(bytes.AsSpan(offset)))
            throw new InvalidDataException("Remove computed properties from the V1 configuration.");
        var config = JsonSerializer.Deserialize<AppConfig>(bytes.AsSpan(offset), Options);
        if (config is not { Version: 1, Zones: not null, Profiles: not null })
            throw new InvalidDataException("Expected a version 1 PadX configuration with zones and profiles.");
        if (config.Zones.Any(zone => zone == null || !ConfigurationValidator.ValidLabel(zone.Id)))
            throw new InvalidDataException("Invalid V1 zone identifier.");
        // Reuse the engine's normalized geometry and unique ID checks.
        try { _ = new GestureRecognizer(config.Zones); }
        catch (ArgumentException ex) { throw new InvalidDataException("Invalid V1 zone geometry or duplicate ID.", ex); }
        foreach (var profile in config.Profiles)
        {
            if (profile?.Bindings == null || !ConfigurationValidator.ValidLabel(profile.Name))
                throw new InvalidDataException("Invalid V1 profile.");
            foreach (var binding in profile.Bindings)
            {
                if (binding?.Actions == null || !ConfigurationValidator.ValidLabel(binding.ZoneId) ||
                    !Enum.IsDefined(binding.Gesture))
                    throw new InvalidDataException("Invalid V1 binding.");
                foreach (var action in binding.Actions)
                {
                    if (action == null || !ConfigurationValidator.ValidLabel(action.Type) ||
                        action.Sensitivity is { } value && (!double.IsFinite(value) || value <= 0) ||
                        action.Minimum is < 0 or > 100 || action.Maximum is < 0 or > 100 ||
                        action.Minimum > action.Maximum ||
                        action.Shortcut != null && (action.Type != ActionConfig.ShortcutType ||
                            !action.Shortcut.Valid() || binding.Gesture is not (GestureKind.Tap or GestureKind.DoubleTap)))
                        throw new InvalidDataException("Invalid V1 action or level settings.");
                }
            }
        }
        return config;
    }
}
