using System.Security.Cryptography;
using System.Text.Json;

namespace PadX.Core.Configuration;

/// <summary>Identifies the serialized configuration values shared by the desktop and Reader.</summary>
public static class ConfigurationRevision
{
    public static string Compute(PadXConfiguration configuration) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(configuration, ConfigurationJson.Options)));
}
