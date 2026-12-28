using System.Globalization;

namespace PadX.App.Services;

/// <summary>Only commands, signed travel and acknowledgements cross the child process boundary.</summary>
internal sealed class ClipboardSession(IUiDispatcher dispatcher, IHistorySource source,
    Action<ClipboardSelection> render, Action hide, Action<HistoryResult> notice,
    Action<IReadOnlyList<HistoryEntry>, int>? copied = null)
{
    private static readonly ReadOnlyMemory<byte> Ok = "OK\n"u8.ToArray();
    private static readonly ReadOnlyMemory<byte> Failed = "FAILED\n"u8.ToArray();
    private bool retained;

    public async Task RunAsync(Stream pipe, CancellationToken token)
    {
        try { await ExchangeAsync(pipe, token); }
        finally { if (!retained) await dispatcher.InvokeAsync(hide, CancellationToken.None); }
    }

    private async Task ExchangeAsync(Stream pipe, CancellationToken token)
    {
        // The caller owns the pipe. Write acknowledgements directly so disconnect does not
        // trigger a writer-disposal flush against a closed peer.
        using var input = new StreamReader(pipe, leaveOpen: true);
        using var selection = new ClipboardSelection(source);
        if (await input.ReadLineAsync(token) != "OPEN")
            return;
        using var opening = CancellationTokenSource.CreateLinkedTokenSource(token);
        opening.CancelAfter(TimeSpan.FromSeconds(5));
        var next = input.ReadLineAsync(token).AsTask();
        Task<HistoryResult>? loading = null;
        await dispatcher.InvokeAsync(() => loading = selection.OpenAsync(opening.Token), token);
        var load = loading!;
        if (await Task.WhenAny(load, next) == next)
        {
            opening.Cancel();
            await load;
            return;
        }
        var status = await load;
        if (status != HistoryResult.Ready)
        {
            await dispatcher.InvokeAsync(() => notice(status), token);
            await pipe.WriteAsync(Failed, token);
            return;
        }
        await dispatcher.InvokeAsync(() => render(selection), token);
        await pipe.WriteAsync(Ok, token);
        while (await next is { } line)
        {
            var parts = line.Split(' ');
            if (parts.Length != 2 || parts[0] is not ("MOVE" or "COMMIT") ||
                !double.TryParse(parts[1], CultureInfo.InvariantCulture, out var offset))
                return;
            var commit = parts[0] == "COMMIT";
            await dispatcher.InvokeAsync(() =>
            {
                token.ThrowIfCancellationRequested();
                var before = selection.Index;
                var entries = selection.Entries;
                status = selection.Move(offset, commit);
                if (commit && status == HistoryResult.Ready && copied != null)
                {
                    copied(entries, selection.Index);
                    retained = true;
                }
                else if (commit)
                    hide();
                else if (selection.Index != before)
                    render(selection);
                if (status != HistoryResult.Ready)
                    notice(status);
            }, token);
            await pipe.WriteAsync(status == HistoryResult.Ready ? Ok : Failed, token);
            if (commit || status != HistoryResult.Ready)
                return;
            next = input.ReadLineAsync(token).AsTask();
        }
    }
}
