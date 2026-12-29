namespace PadX.Core.Configuration;

/// <summary>Versioned request and response framing over the desktop-owned Reader's standard streams.</summary>
public static class ReaderConfigurationProtocol
{
    public const string Prefix = "PADX-READER/1";
    public static string Pause(Guid id, bool paused) => $"{Prefix} SETPAUSE {id:N} {(paused ? 1 : 0)}";

    public static bool TryReadPause(string line, out Guid id, out bool paused)
    {
        id = default;
        paused = false;
        if (line.Length > 64 || line.Split(' ') is not [Prefix, "SETPAUSE", var request, "0" or "1"] ||
            !Guid.TryParseExact(request, "N", out id))
            return false;
        paused = line[^1] == '1';
        return true;
    }

    public static string Modes(Guid id, bool manual, bool practice, bool? fullscreen)
    {
        string reason = manual ? "MANUAL" : fullscreen == true ? "FULLSCREEN" :
            practice ? "PRACTICE" : fullscreen == null ? "UNAVAILABLE" : "NONE";
        return $"{Prefix} MODES {id:N} {(practice ? 1 : 0)} {reason}";
    }

    public static bool TryReadModes(string line, out Guid id, out bool practice, out string reason)
    {
        id = default;
        practice = false;
        reason = "";
        if (line.Length > 80 || line.Split(' ') is not [Prefix, "MODES", var request, var flag, var state] ||
            !Guid.TryParseExact(request, "N", out id) || flag is not ("0" or "1") ||
            state is not ("MANUAL" or "FULLSCREEN" or "PRACTICE" or "UNAVAILABLE" or "NONE"))
            return false;
        if (state == "PRACTICE" && flag != "1" || state is "NONE" or "UNAVAILABLE" && flag != "0")
            return false;
        practice = flag == "1";
        reason = state;
        return true;
    }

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

    public static bool IsRevision(string value) =>
        value.Length == 64 && value.All(character => character is >= '0' and <= '9' or >= 'A' and <= 'F');
}
