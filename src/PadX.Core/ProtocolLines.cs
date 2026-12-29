using System.Text;

namespace PadX.Core;

/// <summary>Limits a newline-delimited protocol before allocating a complete message.</summary>
public sealed class ProtocolLines(TextReader input, int limit)
{
    private readonly char[] buffer = new char[Math.Min(limit + 1, 4096)];
    private int next, count;

    public async ValueTask<string?> ReadAsync(CancellationToken token, bool drainOverflow = false)
    {
        var line = new StringBuilder();
        bool oversized = false;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (next == count)
            {
                count = await input.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false);
                next = 0;
                if (count == 0)
                {
                    if (line.Length == 0) return null;
                    if (drainOverflow) return "[Truncated output discarded]";
                    throw new InvalidDataException("Incomplete IPC message.");
                }
            }
            var end = Array.IndexOf(buffer, '\n', next, count - next);
            int length = (end < 0 ? count : end) - next;
            if (length > limit + 1 - line.Length)
            {
                if (!drainOverflow) throw new InvalidDataException("IPC message too large.");
                oversized = true;
            }
            if (!oversized) line.Append(buffer, next, length);
            next += length;
            if (end < 0) continue;
            next++;
            if (line.Length > 0 && line[^1] == '\r') line.Length--;
            if (oversized || line.Length > limit)
            {
                if (drainOverflow) return "[Oversized output discarded]";
                throw new InvalidDataException("IPC message too large.");
            }
            return line.ToString();
        }
    }
}
