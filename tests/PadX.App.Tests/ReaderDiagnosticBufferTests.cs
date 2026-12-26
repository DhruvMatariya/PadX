using PadX.App.Services;
using PadX.App.ViewModels;
using PadX.Core.Configuration;
using Xunit;

namespace PadX.App.Tests;

public sealed class ReaderDiagnosticBufferTests
{
    [Fact]
    public void RetainsRecentOutputAndErrorsWithoutGrowingIndefinitely()
    {
        var diagnostics = new ReaderDiagnosticBuffer();
        for (var index = 0; index < 150; index++)
            diagnostics.Append("reader", $"event {index:D3}");
        diagnostics.Append("reader error", "Core Audio unavailable");

        var lines = diagnostics.Snapshot().Split(Environment.NewLine);
        Assert.Equal(120, lines.Length);
        Assert.Equal("[reader] event 031", lines[0]);
        Assert.Equal("[reader error] Core Audio unavailable", lines[^1]);
    }

    [Fact]
    public async Task RestartNoticeClearsOnlyAfterReaderLoadsTheSameSavedRevision()
    {
        var manager = new StubReader();
        using var reader = new ReaderControlsViewModel(manager, new InlineDispatcher(), new ReaderDiagnosticBuffer());
        reader.MarkConfigurationSaved();
        var loading = reader.RestartCommand.ExecuteAsync(null);
        reader.MarkConfigurationSaved();
        manager.Finish(ReaderState.Running);
        await loading;
        Assert.True(reader.NeedsRestart);

        loading = reader.RestartCommand.ExecuteAsync(null);
        manager.Finish(ReaderState.Failed);
        await loading;
        Assert.True(reader.NeedsRestart);

        loading = reader.RestartCommand.ExecuteAsync(null);
        manager.Finish(ReaderState.Running);
        await loading;
        Assert.False(reader.NeedsRestart);
    }

    [Fact]
    public async Task RunningReaderAcknowledgesTheExactSavedConfiguration()
    {
        var manager = new StubReader();
        using var reader = new ReaderControlsViewModel(manager, new InlineDispatcher(), new ReaderDiagnosticBuffer());
        var defaults = PadXConfiguration.CreateDefault();
        var saved = defaults with { Global = defaults.Global with { StartInPracticeMode = true } };
        reader.MarkConfigurationSaved(saved);
        var restarting = reader.RestartCommand.ExecuteAsync(null);
        manager.Finish(ReaderState.Running, ConfigurationRevision.Compute(defaults));
        await restarting;
        Assert.True(reader.NeedsRestart);

        restarting = reader.RestartCommand.ExecuteAsync(null);
        manager.Finish(ReaderState.Running, ConfigurationRevision.Compute(saved));
        await restarting;
        Assert.False(reader.NeedsRestart);
    }

    private sealed class StubReader : IReaderProcessManager
    {
        private TaskCompletionSource? loading;
        public ReaderStatus Status { get; private set; } = new(ReaderState.Running, "");
        public event EventHandler<ReaderStatus>? StatusChanged;
        public Task StartAsync(CancellationToken cancellationToken = default) => RestartAsync(cancellationToken);
        public Task StopAsync() => Task.CompletedTask;
        public Task RestartAsync(CancellationToken cancellationToken = default)
        {
            loading = new(TaskCreationOptions.RunContinuationsAsynchronously);
            return loading.Task;
        }

        public void Finish(ReaderState state, string? revision = null)
        {
            Status = new(state, "") { LoadedRevision = revision };
            StatusChanged?.Invoke(this, Status);
            loading!.SetResult();
        }
    }

    private sealed class InlineDispatcher : IUiDispatcher
    {
        public void Post(Action action) => action();
        public Task InvokeAsync(Action action, CancellationToken cancellationToken)
        {
            action();
            return Task.CompletedTask;
        }
    }
}
