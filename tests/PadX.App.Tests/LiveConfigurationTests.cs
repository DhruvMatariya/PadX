using System.Threading.Channels;
using PadX.App.Services;
using PadX.App.ViewModels;
using PadX.Core;
using PadX.Core.Configuration;
using Xunit;

namespace PadX.App.Tests;

public sealed class LiveConfigurationTests
{
    [Fact]
    public async Task ApplyAcknowledgesTheSavedRevisionAndLeavesTheContactAlreadyDownOnItsOldAssignment()
    {
        await using var fixture = new Fixture();
        await fixture.Process.StartAsync();
        var editor = fixture.Editor;
        var child = fixture.Child!;
        child.Frame(0, .60);
        Pick(editor, GestureDirection.Up).Action = editor.Actions.Single(action => action.Id == "volume");
        await editor.ApplyChangesCommand.ExecuteAsync(null);

        var saved = Assert.IsType<PadXConfiguration>((await fixture.Storage.LoadAsync()).Configuration);
        Assert.Equal("volume", saved.DefaultProfile.Zones[0].FindBinding(GestureKind.Slide, GestureDirection.Up)?.Action.Type);
        Assert.Equal(ConfigurationRevision.Compute(saved), fixture.Process.Status.LoadedRevision);
        Assert.Equal("Reader is synchronized.", fixture.Controls.SyncStatus);
        Assert.Equal(1, fixture.Launches);
        Assert.Equal(1, child.Reloads);

        child.Frame(20, .55);
        child.Frame(40, .52);
        child.Frame(60, .52, down: false);
        Assert.Equal("brightness", await fixture.NextWrite());
        child.Slide(120, -.05);
        Assert.Equal("volume", await fixture.NextWrite());
        child.Slide(240, .05);
        Assert.Equal("brightness", await fixture.NextWrite());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExplicitlyUnassignedAndDisabledDirectionsRemainBlockedAfterLiveApply(bool disabled)
    {
        await using var fixture = new Fixture();
        await fixture.Process.StartAsync();
        var row = Pick(fixture.Editor, GestureDirection.Up);
        if (disabled)
        {
            row.Action = fixture.Editor.Actions.Single(option => option.Id == "volume");
            row.Enabled = false;
        }
        else
            row.ClearAssignmentCommand.Execute(null);
        Pick(fixture.Editor, GestureDirection.Down).Action = fixture.Editor.Actions.Single(option => option.Id == "volume");
        await fixture.Editor.ApplyChangesCommand.ExecuteAsync(null);
        fixture.Child!.Slide(0, -.05);
        fixture.Child.Slide(120, .05);
        Assert.Equal("volume", await fixture.NextWrite());
        Assert.False(fixture.Writes.Reader.TryRead(out _));
        Assert.Equal(1, fixture.Launches);
    }

    [Fact]
    public async Task ResetSelectedRestoresTheFactoryActionWithoutApplyingOtherDraftEdits()
    {
        await using var fixture = new Fixture();
        await fixture.Process.StartAsync();
        var editor = fixture.Editor;
        var volume = editor.Actions.Single(option => option.Id == "volume");
        Pick(editor, GestureDirection.None).Action = volume;
        Pick(editor, GestureDirection.Up).Action = volume;
        await editor.ApplyChangesCommand.ExecuteAsync(null);
        var before = fixture.Manager.GetCurrent();
        editor.Preview.SelectedZone = editor.Preview.Zones[1];
        Pick(editor, GestureDirection.None).Minimum = "19";
        editor.Preview.SelectedZone = editor.Preview.Zones[0];
        editor.SelectedBinding = Pick(editor, GestureDirection.Up);
        await editor.ResetBindingCommand.ExecuteAsync(null);

        var saved = Assert.IsType<PadXConfiguration>((await fixture.Storage.LoadAsync()).Configuration);
        Assert.Equal("brightness", saved.DefaultProfile.Zones[0].FindBinding(GestureKind.Slide, GestureDirection.Up)?.Action.Type);
        Assert.Equal("volume", saved.DefaultProfile.Zones[0].FindBinding(GestureKind.Slide, GestureDirection.Down)?.Action.Type);
        Assert.Equal(before.Global, saved.Global);
        Assert.Equal(before.DefaultProfile.Zones[1].Bindings, saved.DefaultProfile.Zones[1].Bindings);
        Assert.True(editor.IsDirty);
        editor.Preview.SelectedZone = editor.Preview.Zones[1];
        Assert.Equal("19", Pick(editor, GestureDirection.None).Minimum);
        Assert.Equal(1, fixture.Launches);
        fixture.Child!.Slide(0, -.05);
        Assert.Equal("brightness", await fixture.NextWrite());
    }

    [Fact]
    public async Task InvalidDraftAndMismatchedDiskRevisionDoNotActivate()
    {
        await using var fixture = new Fixture();
        await fixture.Process.StartAsync();
        var original = fixture.Manager.GetCurrent();
        var invalid = original with { Global = original.Global with { Sensitivity = new(-1, null) } };
        var result = await fixture.Application.ApplyAsync(invalid, original, CancellationToken.None);

        Assert.Equal(ConfigurationStatus.InvalidConfiguration, result.Desktop.Status);
        Assert.Same(original, fixture.Manager.GetCurrent());
        Assert.Equal(ConfigurationStatus.NotFound, (await fixture.Storage.LoadAsync()).Status);
        Assert.Equal(0, fixture.Child!.Reloads);
        Assert.Equal("INVALID", await fixture.Child.ReloadAsync(new string('0', 64), CancellationToken.None));
        var different = original with { Global = original.Global with { StartMinimized = true } };
        Assert.Equal(ConfigurationStatus.Success, (await fixture.Storage.SaveAsync(different)).Status);
        Assert.Equal("MISMATCH", await fixture.Child.ReloadAsync(ConfigurationRevision.Compute(original), CancellationToken.None));
        Assert.Equal(ConfigurationRevision.Compute(original), fixture.Child.LoadedRevision);
    }

    [Fact]
    public async Task RetryAndReconnectUseThePersistedRevisionAfterSynchronizationFailure()
    {
        await using var fixture = new Fixture();
        await fixture.Process.StartAsync();
        fixture.Child!.RejectReload = true;
        Pick(fixture.Editor, GestureDirection.Up).Action = fixture.Editor.Actions.Single(option => option.Id == "volume");
        await fixture.Editor.ApplyChangesCommand.ExecuteAsync(null);

        Assert.Contains("not synchronized", fixture.Editor.Message);
        var saved = Assert.IsType<PadXConfiguration>((await fixture.Storage.LoadAsync()).Configuration);
        var revision = ConfigurationRevision.Compute(saved);
        Assert.NotEqual(revision, fixture.Process.Status.LoadedRevision);
        Assert.True(fixture.Controls.RetrySyncCommand.CanExecute(null));
        fixture.Child.RejectReload = false;
        await fixture.Controls.RetrySyncCommand.ExecuteAsync(null);
        Assert.Equal(revision, fixture.Process.Status.LoadedRevision);

        await fixture.Process.StopAsync();
        Pick(fixture.Editor, GestureDirection.Up).ClearAssignmentCommand.Execute(null);
        await fixture.Editor.ApplyChangesCommand.ExecuteAsync(null);
        Assert.Contains("when it starts", fixture.Editor.Message);
        await fixture.Process.StartAsync();
        Assert.Equal(fixture.Application.SavedRevision, fixture.Process.Status.LoadedRevision);
        Assert.Equal(2, fixture.Launches);
    }

    [Fact]
    public async Task ReaderExitBeforeAcknowledgementKeepsSavedSettingsForTheNextStart()
    {
        await using var fixture = new Fixture();
        await fixture.Process.StartAsync();
        fixture.Child!.ExitDuringReload = true;
        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Process.StatusChanged += (_, status) =>
        {
            if (status.State == ReaderState.Failed)
                failed.TrySetResult();
        };
        Pick(fixture.Editor, GestureDirection.Up).ClearAssignmentCommand.Execute(null);

        await fixture.Editor.ApplyChangesCommand.ExecuteAsync(null);
        await failed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Contains("exited", fixture.Editor.Message);
        Assert.Equal(ConfigurationStatus.Success, (await fixture.Storage.LoadAsync()).Status);
        await fixture.Process.StartAsync();
        Assert.Equal(fixture.Application.SavedRevision, fixture.Process.Status.LoadedRevision);
        Assert.Equal(2, fixture.Launches);
    }

    [Fact]
    public void ProtocolRejectsMalformedOrUnversionedMessagesAndCorrelatesAcknowledgements()
    {
        var id = Guid.NewGuid();
        var revision = ConfigurationRevision.Compute(PadXConfiguration.CreateDefault());
        var request = ReaderConfigurationProtocol.Reload(id, revision);
        Assert.True(ReaderConfigurationProtocol.TryReadReload(request, out var requestId, out var supplied));
        Assert.Equal((id, revision), (requestId, supplied));
        Assert.False(ReaderConfigurationProtocol.TryReadReload(request.Replace("/1", "/2"), out _, out _));
        Assert.False(ReaderConfigurationProtocol.TryReadReload(request + " 1", out _, out _));
        Assert.True(ReaderConfigurationProtocol.TryReadReply(ReaderConfigurationProtocol.Reply(id, revision, "OK"),
            out var replyId, out var activated, out var code));
        Assert.Equal((id, revision, "OK"), (replyId, activated, code));
        Assert.False(ReaderConfigurationProtocol.TryReadReply(ReaderConfigurationProtocol.Reply(id, revision, "OTHER"),
            out _, out _, out _));
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("padx-live-sync-");
        private readonly SlideActionRunner desktopRunner = new(_ => throw new InvalidOperationException(), _ => { });
        private readonly SlideActionRunner hardware;
        public Channel<string> Writes { get; } = Channel.CreateUnbounded<string>();
        public ConfigurationService Storage { get; }
        public IPadXConfigurationManager Manager { get; }
        public ReaderProcessManager Process { get; }
        public ReaderControlsViewModel Controls { get; }
        public ConfigurationApplication Application { get; }
        public GesturesViewModel Editor { get; }
        public Child? Child { get; private set; }
        public int Launches { get; private set; }

        public Fixture()
        {
            var files = new FileConfigurationStorage(directory.FullName);
            Storage = new ConfigurationService(files);
            Manager = new PadXConfigurationManager(Storage, new PadXEngine(PadXConfiguration.CreateDefault(), desktopRunner));
            hardware = new(action => new FakeLevel(() => Writes.Writer.TryWrite(action)), error => Writes.Writer.TryWrite(error.Message));
            Process = new(() => "reader", _ =>
            {
                Launches++;
                return Child = new Child(Storage, files.PrimaryPath, hardware);
            }, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
            Application = new(Manager, Process);
            var dispatcher = new InlineDispatcher();
            Controls = new(Process, dispatcher, new ReaderDiagnosticBuffer(), Application);
            var registry = new LevelActionRegistry([new("brightness", _ => throw new NotSupportedException()),
                new("volume", _ => throw new NotSupportedException())]);
            Editor = new(Manager, dispatcher, new Approve(), registry, Controls, Application);
        }

        public Task<string> NextWrite() => Writes.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

        public async ValueTask DisposeAsync()
        {
            Editor.Dispose();
            Controls.Dispose();
            await Application.StopAsync();
            await Process.DisposeAsync();
            await hardware.DisposeAsync();
            await desktopRunner.DisposeAsync();
            directory.Delete(recursive: true);
        }
    }

    private static GestureBindingDraft Pick(GesturesViewModel editor, GestureDirection direction) =>
        editor.Bindings.Single(binding => binding.Gesture == GestureKind.Slide && binding.Direction == direction);

    private sealed class Child : IReaderChild, IReaderRuntimeInfo, IReaderConfigurationChannel
    {
        private readonly ConfigurationService storage;
        private readonly string primaryPath;
        private readonly TaskCompletionSource<int> exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private PadXEngine engine = null!;
        public Task Ready { get; }
        public Task<int> Exit => exit.Task;
        public string? LastError => null;
        public string? LoadedRevision { get; private set; }
        public string? PauseReason => null;
        public event Action? RuntimeChanged { add { } remove { } }
        public bool RejectReload { get; set; }
        public bool ExitDuringReload { get; set; }
        public int Reloads { get; private set; }

        public Child(ConfigurationService storage, string primaryPath, SlideActionRunner runner)
        {
            this.storage = storage;
            this.primaryPath = primaryPath;
            Ready = InitializeAsync(runner);
        }

        private async Task InitializeAsync(SlideActionRunner runner)
        {
            var startup = await RuntimeConfiguration.LoadAsync(storage);
            engine = new(startup.Configuration, runner);
            LoadedRevision = ConfigurationRevision.Compute(startup.Configuration);
        }

        public async Task<string> ReloadAsync(string revision, CancellationToken cancellationToken)
        {
            Reloads++;
            if (ExitDuringReload)
            {
                exit.TrySetResult(1);
                return "INVALID";
            }
            if (RejectReload)
                return "INVALID";
            var outcome = await ReaderConfigurationReload.ActivateAsync(storage, primaryPath, revision, engine, cancellationToken);
            if (outcome.Snapshot is not null)
                LoadedRevision = ConfigurationRevision.Compute(outcome.Snapshot);
            return outcome.Code;
        }

        public void RequestStop() => exit.TrySetResult(0);
        public void Kill() => exit.TrySetResult(1);
        public void Dispose() => engine.Shutdown();

        public void Frame(int time, double y, bool down = true) =>
            engine.ProcessFrame(new(DateTimeOffset.UnixEpoch.AddMilliseconds(time), [new(1, .08, y, down, true)]));

        public void Slide(int time, double delta)
        {
            Frame(time, .5);
            Frame(time + 20, .5 + delta);
            Frame(time + 40, .5 + 1.5 * delta);
            Frame(time + 60, .5 + 1.5 * delta, down: false);
        }
    }

    private sealed class FakeLevel(Action write) : ILevelControl
    {
        public int ReadLevel() => 50;
        public LevelChange SetLevel(int percent) { write(); return new(50, percent); }
        public void Dispose() { }
    }

    private sealed class Approve : IZoneEditorConfirmation
    {
        public bool Confirm(string title, string message) => true;
    }

    private sealed class InlineDispatcher : IUiDispatcher
    {
        public void Post(Action callback) => callback();
        public Task InvokeAsync(Action action, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            action();
            return Task.CompletedTask;
        }
    }
}
