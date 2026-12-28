namespace PadX.App.Services;

internal sealed record HistoryRecord(object Item, DateTimeOffset Timestamp);

internal static class ClipboardRetention
{
    public static int Remove(IEnumerable<HistoryRecord> items, Func<object, bool> delete,
        DateTimeOffset? expiredAt = null)
    {
        int removed = 0;
        foreach (var entry in items)
        {
            if (expiredAt is { } now && now - entry.Timestamp < TimeSpan.FromHours(24))
                continue;
            if (delete(entry.Item))
                removed++;
        }
        return removed;
    }
}
