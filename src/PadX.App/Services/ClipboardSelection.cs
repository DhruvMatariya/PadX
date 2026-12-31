namespace PadX.App.Services;

internal enum HistoryResult { Ready, Disabled, Empty, Denied, Deleted, Failed, Unsupported }
internal sealed record HistoryEntry(string Preview, bool IsText, object Native)
{
    public bool IsImage { get; init; }
    public bool CanCopy => IsText || IsImage;
    public override string ToString() => IsText ? "Text item" : IsImage ? "Image" : "Unsupported item";

    public static string Shorten(string text)
    {
        var length = Math.Min(72, text.Length);
        if (length > 0 && char.IsHighSurrogate(text[length - 1]))
            length--;
        var prefix = text[..length].ReplaceLineEndings(" ").Replace('\t', ' ');
        return text.Length > 72 ? prefix + "…" : prefix;
    }
}

internal static class HistoryPreviews
{
    // Overlap WinRT text requests on the calling dispatcher. Keep item order and
    // never retain clipboard data across sessions or start one worker per entry.
    internal static async Task<HistoryEntry[]> ReadAsync<T>(IReadOnlyList<T> items,
        Func<T, CancellationToken, Task<HistoryEntry>> read, CancellationToken token)
    {
        var entries = new HistoryEntry[items.Count];
        int next = -1;
        async Task ReadNextAsync()
        {
            while (true)
            {
                int index = Interlocked.Increment(ref next);
                if (index >= entries.Length) return;
                token.ThrowIfCancellationRequested();
                entries[index] = await read(items[index], token);
            }
        }

        await Task.WhenAll(Enumerable.Range(0, Math.Min(4, entries.Length)).Select(_ => ReadNextAsync()));
        token.ThrowIfCancellationRequested();
        return entries;
    }
}

internal interface IHistorySource
{
    Task<(HistoryResult Status, IReadOnlyList<HistoryEntry> Entries)> ReadAsync(CancellationToken token);
    HistoryResult Select(object native);
}

internal sealed class ClipboardSelection(IHistorySource source) : IDisposable
{
    public IReadOnlyList<HistoryEntry> Entries { get; private set; } = [];
    public int Index { get; private set; }
    private double last;
    private double position;
    private bool closed;

    public async Task<HistoryResult> OpenAsync(CancellationToken token)
    {
        try
        {
            var result = await source.ReadAsync(token);
            if (closed || token.IsCancellationRequested)
                return HistoryResult.Failed;
            if (result.Status != HistoryResult.Ready)
                return result.Status;
            Entries = result.Entries;
            if (Entries.Count == 0)
                return HistoryResult.Empty;
            position = Index = (Entries.Count - 1) / 2;
            return HistoryResult.Ready;
        }
        catch (UnauthorizedAccessException) { return HistoryResult.Denied; }
        catch (Exception) { return HistoryResult.Failed; }
    }

    public HistoryResult Move(double offset, bool commit)
    {
        if (closed || Entries.Count == 0 || !double.IsFinite(offset))
            return HistoryResult.Failed;
        position = Math.Clamp(position + (offset - last), 0, Entries.Count - 1);
        last = offset;
        Index = (int)Math.Round(position, MidpointRounding.AwayFromZero);
        if (!commit)
            return HistoryResult.Ready;
        try
        {
            var entry = Entries[Index];
            return entry.CanCopy ? source.Select(entry.Native) : HistoryResult.Unsupported;
        }
        catch (UnauthorizedAccessException) { return HistoryResult.Denied; }
        catch (Exception) { return HistoryResult.Failed; }
        finally { Dispose(); }
    }

    public void Dispose()
    {
        Entries = [];
        closed = true;
    }
}
