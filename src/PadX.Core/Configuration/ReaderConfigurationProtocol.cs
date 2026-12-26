namespace PadX.Core.Configuration;

/// <summary>Versioned request and response framing over the desktop-owned Reader's standard streams.</summary>
public static class ReaderConfigurationProtocol
{
    public const string Prefix = "PADX-READER/1";
    public static string Reload(Guid id, string revision) => $"{Prefix} RELOAD {id:N} {revision}";
    public static string Reply(Guid id, string revision, string result) => $"{Prefix} SYNC {id:N} {revision} {result}";

    public static bool TryReadReload(string line, out Guid id, out string revision)
    {
        id = default;
        revision = "";
        if (line.Length != Prefix.Length + 6 + 3 + 32 + 64 || line.Split(' ') is not [Prefix, "RELOAD", var request, var fingerprint] ||
            !Guid.TryParseExact(request, "N", out id) || !IsRevision(fingerprint))
            return false;
        revision = fingerprint;
        return true;
    }

    public static bool TryReadReply(string line, out Guid id, out string revision, out string result)
    {
        id = default;
        revision = result = "";
        if (line.Length > 148 || line.Split(' ') is not [Prefix, "SYNC", var request, var fingerprint, var code] ||
            !Guid.TryParseExact(request, "N", out id) || !IsRevision(fingerprint) ||
            code is not ("OK" or "INVALID" or "MISMATCH"))
            return false;
        revision = fingerprint;
        result = code;
        return true;
    }

    private static bool IsRevision(string value) =>
        value.Length == 64 && value.All(character => character is >= '0' and <= '9' or >= 'A' and <= 'F');
}
