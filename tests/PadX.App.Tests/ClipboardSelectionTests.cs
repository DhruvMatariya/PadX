using System.IO.Pipes;
using PadX.App.Services;
using Xunit;

namespace PadX.App.Tests;

public sealed class ClipboardSelectionTests
{
    [Fact]
    public async Task PreviewReadsOverlapWithinBoundAndKeepWindowsOrder()
    {
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = 0;
        var items = Enumerable.Range(0, 10).ToArray();
        var reading = HistoryPreviews.ReadAsync(items, async (item, token) =>
        {
            Interlocked.Increment(ref started);
            if (item < 4) await blocked.Task.WaitAsync(token);
            return new HistoryEntry(item.ToString(), true, item);
        }, CancellationToken.None);
        Assert.Equal(4, started);
        blocked.SetResult();
        Assert.Equal(items, (await reading).Select(entry => (int)entry.Native));
    }

    [Fact]
    public async Task CancelledPreviewStopsBeforeStartingMoreReads()
    {
        using var source = new CancellationTokenSource();
        int count = 0;
        var reading = HistoryPreviews.ReadAsync(Enumerable.Range(0, 12).ToArray(), async (item, token) =>
        {
            Interlocked.Increment(ref count);
            await Task.Delay(Timeout.Infinite, token);
            return new HistoryEntry("", true, item);
        }, source.Token);
        source.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading);
        Assert.Equal(4, count);
    }

    private sealed class Immediate : IUiDispatcher
    {
        public void Post(Action action) => action();
        public Task InvokeAsync(Action action, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            action();
            return Task.CompletedTask;
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task ReaderPipeRetainsReviewOnlyAfterSuccessfulCommit(bool commit, bool review)
    {
        var source = new History { Entries = [new("sensitive text", true, new object()), new("other text", true, new object())] };
        ClipboardSelection? displayed = null;
        var visible = false;
        int? reviewed = null;
        void Review(IReadOnlyList<HistoryEntry> entries, int index)
        {
            Assert.Same(source.Entries[index].Native, source.Selected);
            reviewed = index;
        }
        var session = new ClipboardSession(new Immediate(), source, selection =>
        {
            displayed = selection;
            visible = true;
        }, () => visible = false, _ => throw new InvalidOperationException(), review ? Review : null);
        var name = $"padx-{Guid.NewGuid():N}";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var connected = server.WaitForConnectionAsync(timeout.Token);
        Task running;
        using (var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            await client.ConnectAsync(timeout.Token);
            await connected;
            running = session.RunAsync(server, timeout.Token);
            using var reader = new StreamReader(client);
            using var writer = new StreamWriter(client) { AutoFlush = true };
            await writer.WriteLineAsync("OPEN");
            Assert.Equal("OK", await reader.ReadLineAsync(timeout.Token));
            Assert.True(visible);
            await writer.WriteLineAsync("MOVE 1");
            Assert.Equal("OK", await reader.ReadLineAsync(timeout.Token));
            Assert.Equal(1, displayed!.Index);
            if (commit)
            {
                await writer.WriteLineAsync("COMMIT 0");
                Assert.Equal("OK", await reader.ReadLineAsync(timeout.Token));
            }
        }
        await running.WaitAsync(timeout.Token);
        Assert.Equal(commit && review, visible);
        Assert.Equal(commit && review ? 0 : (int?)null, reviewed);
        Assert.Empty(displayed!.Entries);
        Assert.Same(commit ? source.Entries[0].Native : null, source.Selected);
    }

    [Theory]
    [InlineData("COMMIT NaN")]
    [InlineData("COMMIT 1e999")]
    [InlineData("COMMIT 1,000")]
    [InlineData("COMMIT 1 extra")]
    [InlineData("UNKNOWN 0")]
    public async Task InvalidCommandCannotCommitOrReturnClipboardContent(string command)
    {
        var source = new History { Entries = [new("private clipboard sample", true, new object())] };
        bool visible = false;
        var session = new ClipboardSession(new Immediate(), source, _ => visible = true,
            () => visible = false, _ => throw new InvalidOperationException());
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var name = "padx-test-" + Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var connected = server.WaitForConnectionAsync(timeout.Token);
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(timeout.Token);
        await connected;
        var running = session.RunAsync(server, timeout.Token);
        using var input = new StreamReader(client);
        await client.WriteAsync("OPEN\n"u8.ToArray(), timeout.Token);
        Assert.Equal("OK", await input.ReadLineAsync(timeout.Token));
        Assert.True(visible);
        await client.WriteAsync(System.Text.Encoding.UTF8.GetBytes(command + "\n"), timeout.Token);
        await running.WaitAsync(timeout.Token);
        server.Dispose();
        Assert.Equal("", await input.ReadToEndAsync(timeout.Token));
        Assert.False(visible);
        Assert.Null(source.Selected);
    }

    private sealed class History : IHistorySource
    {
        public HistoryResult ReadStatus = HistoryResult.Ready;
        public HistoryResult WriteStatus = HistoryResult.Ready;
        public List<HistoryEntry> Entries = [];
        public object? Selected;
        public Exception? Error;
        public Task<(HistoryResult, IReadOnlyList<HistoryEntry>)> ReadAsync(CancellationToken token) =>
            Error != null ? throw Error : Task.FromResult<(HistoryResult, IReadOnlyList<HistoryEntry>)>((ReadStatus, Entries));
        public HistoryResult Select(object item)
        {
            if (WriteStatus == HistoryResult.Ready)
                Selected = item;
            return WriteStatus;
        }
    }

    [Fact]
    public void CleanupKeepsRecentItemsAndDeletesOnlyExpiredWindowsHandles()
    {
        var now = DateTimeOffset.UtcNow;
        HistoryRecord[] items = [new("old", now.AddDays(-2)), new("boundary", now.AddHours(-24)),
            new("new", now.AddHours(-24).AddTicks(1)), new("future", now.AddHours(1))];
        var calls = new List<object>();
        int count = ClipboardRetention.Remove(items, item =>
        {
            calls.Add(item);
            return !item.Equals("old");
        }, now);
        Assert.Equal(1, count);
        Assert.Equal(new object[] { "old", "boundary" }, calls);
    }

    [Fact]
    public void ManualDeletionUsesOnlyTheReviewedSnapshot()
    {
        var now = DateTimeOffset.UtcNow;
        HistoryRecord[] items = [new("one", now), new("two", now)];
        var deleted = new List<object>();
        Assert.Equal(1, ClipboardRetention.Remove([items[1]], item => { deleted.Add(item); return true; }));
        Assert.Equal("two", Assert.Single(deleted));
        Assert.Equal(2, ClipboardRetention.Remove(items, _ => true));
    }

    [Fact]
    public async Task FractionalMovementReversesAtBoundsAndCommitsOriginalNativeItem()
    {
        var source = new History();
        for (var i = 0; i < 5; i++)
            source.Entries.Add(new(HistoryEntry.Shorten(new string('x', 200)), true, new object()));
        using var session = new ClipboardSelection(source);
        Assert.Equal(HistoryResult.Ready, await session.OpenAsync(default));
        Assert.Equal(2, session.Index);
        Assert.Equal(73, session.Entries[0].Preview.Length);
        session.Move(-.2, false);
        Assert.Equal(2, session.Index);
        session.Move(-1, false);
        Assert.Equal(1, session.Index);
        session.Move(-10, false);
        Assert.Equal(0, session.Index);
        session.Move(-9, false);
        Assert.Equal(1, session.Index);
        session.Move(9, false);
        Assert.Equal(4, session.Index);
        Assert.Null(source.Selected);
        Assert.Equal(HistoryResult.Ready, session.Move(8, true));
        Assert.Same(source.Entries[3].Native, source.Selected);
        Assert.Empty(session.Entries);
    }

    [Fact]
    public async Task ErrorsAndDisabledOrEmptyHistoryCannotCommit()
    {
        var source = new History();
        using var session = new ClipboardSelection(source);
        Assert.Equal(HistoryResult.Empty, await session.OpenAsync(default));
        source.ReadStatus = HistoryResult.Disabled;
        Assert.Equal(HistoryResult.Disabled, await session.OpenAsync(default));
        source.Error = new UnauthorizedAccessException("private clipboard preview");
        Assert.Equal(HistoryResult.Denied, await session.OpenAsync(default));
        source.Error = new IOException("private clipboard preview");
        Assert.Equal(HistoryResult.Failed, await session.OpenAsync(default));
        Assert.Equal(HistoryResult.Failed, session.Move(0, true));
        Assert.Null(source.Selected);
    }

    [Fact]
    public async Task ImageSelectionCommitsTheOriginalWindowsItemOnlyOnLift()
    {
        var image = new object();
        var source = new History { Entries = [new("Image", false, image) { IsImage = true }] };
        using var selection = new ClipboardSelection(source);
        Assert.Equal(HistoryResult.Ready, await selection.OpenAsync(default));
        Assert.Equal(HistoryResult.Ready, selection.Move(0, false));
        Assert.Null(source.Selected);
        Assert.Equal(HistoryResult.Ready, selection.Move(0, true));
        Assert.Same(image, source.Selected);
    }

    [Fact]
    public async Task DisconnectUnsupportedAndDeletedItemsNeverReplaceTheClipboard()
    {
        var source = new History { Entries = [new("Files", false, new object()), new("Text", true, new object())] };
        using var disconnected = new ClipboardSelection(source);
        await disconnected.OpenAsync(default);
        disconnected.Move(1, false);
        disconnected.Dispose();
        Assert.Empty(disconnected.Entries);
        Assert.Equal(HistoryResult.Failed, disconnected.Move(1, true));
        using var unsupported = new ClipboardSelection(source);
        await unsupported.OpenAsync(default);
        Assert.Equal(HistoryResult.Unsupported, unsupported.Move(0, true));
        using var deleted = new ClipboardSelection(source);
        source.WriteStatus = HistoryResult.Deleted;
        await deleted.OpenAsync(default);
        Assert.Equal(HistoryResult.Deleted, deleted.Move(1, true));
        Assert.Null(source.Selected);
    }
}
