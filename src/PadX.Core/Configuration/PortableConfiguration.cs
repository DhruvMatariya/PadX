using System.Text.Json;

namespace PadX.Core.Configuration;

/// <summary>Additional limits at the sharing boundary, before creating the V2 object graph.</summary>
internal static class PortableConfiguration
{
    internal const int MaxBytes = 4 * 1024 * 1024;

    internal static string? Check(JsonElement root, int size)
    {
        if (size > MaxBytes)
            return "Shared configurations cannot exceed 4 MiB.";
        int nodes = 0;
        return Visit(root, "", 0);

        string? Visit(JsonElement element, string field, int depth)
        {
            if (++nodes > 100_000 || depth > 20)
                return "This configuration is too large or too deeply nested.";
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var property in element.EnumerateObject())
                    {
                        // JsonIgnore members may otherwise be accepted and silently discarded.
                        if (property.Name is "identity" or "isSuppressed" || property.Name.Length > 64)
                            return "Unsupported configuration property.";
                        if (Visit(property.Value, property.Name, depth + 1) is { } error)
                            return error;
                    }
                    break;
                case JsonValueKind.Array:
                    var limit = field switch { "bindings" => 8, "applicationProfiles" or "zones" or "applicationRules" => 256, _ => 0 };
                    if (element.GetArrayLength() > limit)
                        return $"Unsupported collection or too many entries in {field} (limit {limit}).";
                    foreach (var item in element.EnumerateArray())
                        if (Visit(item, field, depth + 1) is { } error)
                            return error;
                    break;
                case JsonValueKind.String:
                    var text = element.GetString()!;
                    if (text.Length > 512 || text.Any(char.IsControl) ||
                        text.Any(ch => ch is >= '\u202a' and <= '\u202e' or >= '\u2066' and <= '\u2069'))
                        return $"Invalid or overly long text in {field}.";
                    if (field is "displayName" or "id" &&
                        (text.Contains(":\\") || text.Contains(":/") || text.Contains("\\\\") || text.StartsWith('/')))
                        return "Remove machine-specific paths from names and IDs before sharing.";
                    if (field is "gesture" or "direction" or "operation" or "theme" or "position" or "layout" or "palette" or "effect"
                        && (text.Contains(',') || text.Trim() != text))
                        return $"Expected one value for {field}.";
                    break;
            }
            return null;
        }
    }
}
