using System.Collections.Concurrent;
using System.Globalization;
using System.Threading.Channels;
using PadX.App.Services;
using PadX.App.ViewModels;
using PadX.Core;
using PadX.Core.Configuration;
using Xunit;

namespace PadX.App.Tests;

public sealed class GesturesEditorTests
{
    [Fact]
    public async Task ZoneSelectionShowsAxisAndNonExecutableRecognitionHonestly()
    {
        await using var fixture = new Fixture();
        var editor = fixture.Editor;
        Assert.Equal("Left edge", editor.Preview.SelectedZone?.Name);
        Assert.Equal(8, editor.Bindings.Count);
        Assert.False(Row(editor, GestureDirection.Left).IsCompatible);
        Assert.True(Row(editor, GestureDirection.Up).IsCompatible);
        Assert.Contains("slides only", editor.Bindings.Single(row => row.Gesture == GestureKind.Tap).Behavior);
        editor.Preview.SelectedZone = editor.Preview.Zones[1];
        Assert.Equal("Volume", Row(editor, GestureDirection.None).Action?.Name);
    }

    [Fact]
    public async Task BindingsAreCreatedAndClearedWithoutOverwritingEitherDirectionFallback()
    {
        await using var fixture = new Fixture();
        var editor = fixture.Editor;
        var volume = editor.Actions.Single(choice => choice.Id == "volume");
        var up = Row(editor, GestureDirection.Up);
        up.Action = volume;
        up.Enabled = false;
        up.Minimum = "10";
        up.Maximum = "85";
        up.Cursor = up.CursorChoices.Single(choice => choice.Value == false);
        up.CustomFeedback = true;
        up.FeedbackEnabled = false;
        up.FeedbackDuration = "1600";
        up.FeedbackPosition = FeedbackPosition.TopCenter;
        Assert.True(editor.IsDirty);
        Assert.Single(fixture.Manager.GetCurrent().DefaultProfile.Zones[0].Bindings);
        editor.ApplyChangesCommand.Execute(null);
        var bindings = fixture.Manager.GetCurrent().DefaultProfile.Zones[0].Bindings;
        Assert.Equal("brightness", bindings[0].Action.Type);
        Assert.Equal("volume", bindings[1].Action.Type);
        Assert.False(bindings[1].Enabled);
        Assert.Equal(10, bindings[1].Action.Minimum);
        Assert.Equal(85, bindings[1].Action.Maximum);
        Assert.False(bindings[1].Action.LockCursor);
        Assert.Equal(1600, bindings[1].Feedback?.DurationMilliseconds);
        Assert.Equal(FeedbackPosition.TopCenter, bindings[1].Feedback?.Position);

        Row(editor, GestureDirection.Up).Action = editor.Actions[0];
        editor.ApplyChangesCommand.Execute(null);
        Assert.Single(fixture.Manager.GetCurrent().DefaultProfile.Zones[0].Bindings);
    }

    [Fact]
    public async Task BindingSensitivityInheritsAndCanOverrideWithoutChangingOtherScopes()
    {
        var initial = PadXConfiguration.CreateDefault();
        var zone = initial.DefaultProfile.Zones[0] with { Sensitivity = new(Brightness: 610) };
        var configuration = initial with { DefaultProfile = initial.DefaultProfile with { Zones = [zone] } };
        await using var fixture = new Fixture(configuration);
        var editor = fixture.Editor;
        var row = Row(editor, GestureDirection.None);
        Assert.Contains("610", row.EffectiveSensitivity);
        Assert.EndsWith("zone", row.EffectiveSensitivity);
        row.Sensitivity = 725.ToString(CultureInfo.CurrentCulture);
        Assert.EndsWith("binding", row.EffectiveSensitivity);
        editor.ApplyChangesCommand.Execute(null);

        var applied = fixture.Manager.GetCurrent().DefaultProfile.Zones[0];
        Assert.Equal(610, applied.Sensitivity?.Brightness);
        Assert.Equal(725, applied.Bindings[0].Action.Sensitivity);
    }

    [Theory]
    [InlineData("NaN", "", "")]
    [InlineData("-15", "", "")]
    [InlineData("500", "99", "10")]
    public async Task InvalidSettingsRemainInDraftAndDisableApply(string sensitivity, string minimum, string maximum)
    {
        await using var fixture = new Fixture();
        var editor = fixture.Editor;
        var row = Row(editor, GestureDirection.None);
        row.Sensitivity = sensitivity;
        row.Minimum = minimum;
        row.Maximum = maximum;
        Assert.NotEmpty(editor.Errors);
        Assert.True(editor.IsDirty);
        Assert.False(editor.ApplyChangesCommand.CanExecute(null));
        editor.ApplyChangesCommand.Execute(null);
        Assert.Null(fixture.Manager.GetCurrent().DefaultProfile.Zones[0].Bindings[0].Action.Sensitivity);
    }

    [Fact]
    public async Task SaveUsesTheAppliedRevisionAndResetDetectsExternalEdits()
    {
        await using var fixture = new Fixture();
        var editor = fixture.Editor;
        Row(editor, GestureDirection.None).Minimum = "12";
        Assert.False(editor.SaveChangesCommand.CanExecute(null));
        editor.ApplyChangesCommand.Execute(null);
        Row(editor, GestureDirection.None).Minimum = "22";
        await editor.SaveChangesCommand.ExecuteAsync(null);
        Assert.Equal(12, (await fixture.Service.LoadAsync()).Configuration!.DefaultProfile.Zones[0].Bindings[0].Action.Minimum);

        fixture.Manager.RestoreDefaults();
        editor.ApplyChangesCommand.Execute(null); // Before the Dispatcher delivers the external notification.
        Assert.True(editor.HasConflict);
        Assert.Equal("22", Row(editor, GestureDirection.None).Minimum);
        editor.ResetDraftCommand.Execute(null);
        fixture.Dispatcher.Drain();
        Assert.False(editor.HasConflict);
        Assert.False(editor.IsDirty);
        Assert.Empty(Row(editor, GestureDirection.None).Minimum);
    }

    [Fact]
    public async Task GestureChoicesFilterTheAxisAndExplainFallbackAndStoredOnlyAssignments()
    {
        await using var fixture = new Fixture();
        var editor = fixture.Editor;
        Assert.DoesNotContain(editor.VisibleBindings, row => row.Direction is GestureDirection.Left or GestureDirection.Right);
        var up = Row(editor, GestureDirection.Up);
        Assert.Contains("Brightness", up.RowStatus);
        up.Action = editor.Actions.Single(choice => choice.Id == "volume");
        up.Enabled = false;
        Assert.Contains("Disabled", up.RowStatus);
        Assert.Null(up.FallbackStatus);
        up.ClearAssignmentCommand.Execute(null);
        Assert.Equal("Unassigned · no action", up.RowStatus);
        Assert.Null(up.FallbackStatus);

        var tap = editor.VisibleBindings.Single(row => row.Gesture == GestureKind.Tap);
        tap.Action = editor.Actions.Single(choice => choice.Id == "volume");
        Assert.Contains("Stored only", tap.RowStatus);
        Assert.False(tap.ShowLevelSettings);
        Assert.Empty(editor.Errors);

        Row(editor, GestureDirection.Left).Action = tap.Action;
        Assert.False(editor.ApplyChangesCommand.CanExecute(null));
        Assert.Contains(editor.Errors, error => error.Contains("long axis", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RestoringAssignmentsIsDraftOnlyAndLeavesOtherZonesUntouched()
    {
        await using var fixture = new Fixture();
        var editor = fixture.Editor;
        Row(editor, GestureDirection.None).Action = editor.Actions.Single(choice => choice.Id == "volume");
        editor.ApplyChangesCommand.Execute(null);
        editor.Preview.SelectedZone = editor.Preview.Zones[1];
        Row(editor, GestureDirection.None).Minimum = "12";
        editor.Preview.SelectedZone = editor.Preview.Zones[0];
        editor.RestoreDefaultAssignmentsCommand.Execute(null);

        Assert.Equal("brightness", Row(editor, GestureDirection.None).Action?.Id);
        Assert.Equal("volume", fixture.Manager.GetCurrent().DefaultProfile.Zones[0].Bindings[0].Action.Type);
        editor.Preview.SelectedZone = editor.Preview.Zones[1];
        Assert.Equal("12", Row(editor, GestureDirection.None).Minimum);
        Assert.True(editor.IsDirty);
    }

    [Theory]
    [InlineData(GestureDirection.Up, "inherit", "brightness", "brightness")]
    [InlineData(GestureDirection.Up, "volume", "volume", "brightness")]
    [InlineData(GestureDirection.Up, "unassigned", null, "brightness")]
    [InlineData(GestureDirection.Up, "disabled", null, "brightness")]
    [InlineData(GestureDirection.Down, "volume", "brightness", "volume")]
    public async Task ReaderStartupUsesSavedLeftDirectionalAssignmentsAfterSwitchingZones(GestureDirection direction,
        string choice, string? upAction, string? downAction)
    {
        await using var fixture = new Fixture();
        var editor = fixture.Editor;
        var row = Row(editor, direction);
        if (choice is "volume" or "disabled")
        {
            row.Action = editor.Actions.Single(action => action.Id == "volume");
            row.Enabled = choice != "disabled";
        }
        else if (choice == "unassigned")
            row.ClearAssignmentCommand.Execute(null);

        editor.Preview.SelectedZone = editor.Preview.Zones[1];
        editor.Preview.SelectedZone = editor.Preview.Zones[0];
        Assert.Same(row, Row(editor, direction));
        if (choice != "inherit")
        {
            editor.ApplyChangesCommand.Execute(null);
            await editor.SaveChangesCommand.ExecuteAsync(null);
        }

        var readerStartup = await RuntimeConfiguration.LoadAsync(fixture.Service);
        Assert.Equal(choice == "inherit" ? ConfigurationStatus.NotFound : ConfigurationStatus.Success, readerStartup.StoreResult.Status);
        Assert.Equal(ConfigurationRevision.Compute(fixture.Manager.GetCurrent()), ConfigurationRevision.Compute(readerStartup.Configuration));
        var writes = Channel.CreateUnbounded<string>();
        var expected = new[] { upAction, downAction, "volume" }.OfType<string>().ToArray();
        var actual = new List<string>();
        await using (var runner = new SlideActionRunner(action => new TestLevel(() => writes.Writer.TryWrite(action)),
                         error => writes.Writer.TryWrite(error.Message)))
        {
            var engine = new PadXEngine(readerStartup.Configuration, runner);
            Slide(engine, 0, -.05);
            Slide(engine, 150, .05);
            Slide(engine, 300, -.05, x: .9);
            for (var i = 0; i < expected.Length; i++)
                actual.Add(await writes.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
        }
        while (writes.Reader.TryRead(out var write))
            actual.Add(write);
        Assert.Equal(expected, actual);
    }

    private static void Slide(PadXEngine engine, int offset, double direction, double x = .08)
    {
        var start = DateTimeOffset.UnixEpoch.AddMilliseconds(offset);
        engine.ProcessFrame(new(start, [new(1, x, .5, true, true)]));
        engine.ProcessFrame(new(start.AddMilliseconds(20), [new(1, x, .5 + direction, true, true)]));
        engine.ProcessFrame(new(start.AddMilliseconds(40), [new(1, x, .5 + direction * 1.5, true, true)]));
        engine.ProcessFrame(new(start.AddMilliseconds(60), [new(1, x, .5 + direction * 1.5, false, true)]));
    }

    private sealed class TestLevel(Action write) : ILevelControl
    {
        public int ReadLevel() => 50;
        public LevelChange SetLevel(int percent)
        {
            write();
            return new(50, percent);
        }
        public void Dispose() { }
    }

    private static GestureBindingDraft Row(GesturesViewModel editor, GestureDirection direction) =>
        editor.Bindings.Single(binding => binding.Gesture == GestureKind.Slide && binding.Direction == direction);

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("padx-gestures-");
        private readonly SlideActionRunner runner = new(_ => throw new InvalidOperationException(), _ => { });
        public ConfigurationService Service { get; }
        public IPadXConfigurationManager Manager { get; }
        public GesturesViewModel Editor { get; }
        public QueuedDispatcher Dispatcher { get; } = new();

        public Fixture(PadXConfiguration? initial = null)
        {
            Service = new(new FileConfigurationStorage(directory.FullName));
            Manager = new PadXConfigurationManager(Service, new PadXEngine(initial ?? PadXConfiguration.CreateDefault(), runner));
            var registry = new LevelActionRegistry([
                new("brightness", _ => throw new InvalidOperationException(), true),
                new("volume", _ => throw new InvalidOperationException(), true)
            ]);
            Editor = new(Manager, Dispatcher, new Approve(), registry);
        }

        public async ValueTask DisposeAsync()
        {
            Editor.Dispose();
            await runner.DisposeAsync();
            directory.Delete(recursive: true);
        }
    }

    private sealed class Approve : IZoneEditorConfirmation
    {
        public bool Confirm(string title, string message) => true;
    }

    private sealed class QueuedDispatcher : IUiDispatcher
    {
        private readonly ConcurrentQueue<Action> queue = new();
        public void Post(Action action) => queue.Enqueue(action);
        public Task InvokeAsync(Action action, CancellationToken cancellationToken) => throw new NotSupportedException();
        public void Drain()
        {
            while (queue.TryDequeue(out var action))
                action();
        }
    }
}
