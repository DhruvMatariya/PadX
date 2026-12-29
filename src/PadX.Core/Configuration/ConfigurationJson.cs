using System.Text.Json;
using System.Text.Json.Serialization;

namespace PadX.Core.Configuration;

/// <summary>Serialization rules for the profile-based configuration document.</summary>
public static class ConfigurationJson
{
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    // Count tokens before constructing a potentially large object graph from a local file.
    internal static bool HasComputedFields(ReadOnlySpan<byte> bytes)
    {
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { MaxDepth = 32 });
        int tokens = 0;
        bool computed = false;
        while (reader.Read())
        {
            if (++tokens > 500_000)
                throw new InvalidDataException("Too many configuration values.");
            if (reader.TokenType == JsonTokenType.PropertyName &&
                (reader.ValueTextEquals("identity") || reader.ValueTextEquals("isSuppressed")))
                computed = true;
        }
        return computed;
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            RespectRequiredConstructorParameters = true,
            PropertyNameCaseInsensitive = false,
            NumberHandling = JsonNumberHandling.Strict,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}
