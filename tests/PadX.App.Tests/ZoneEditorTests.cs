using System.Collections.Concurrent;
using System.Globalization;
using PadX.App.Services;
using PadX.App.ViewModels;
using PadX.Core;
using PadX.Core.Configuration;
using Xunit;

namespace PadX.App.Tests;

public sealed class ZoneEditorTests
{
    [Fact]
    public async Task DraftIsolatedAndRevertingFieldsClearsDirtyState()
    {
        await using var fixture = new Fixture();
        var editor = fixture.Editor;
        var first = editor.Zones[0];
        Assert.Same(first, editor.SelectedZone);
        var original = first.Name;
        first.Name = "Revised name";
        first.Enabled = false;
        Assert.True(editor.IsDirty);
        Assert.True(editor.ApplyChangesCommand.CanExecute(null));
        Assert.Equal(original, fixture.Manager.GetCurrent().DefaultProfile.Zones[0].DisplayName);
        Assert.True(fixture.Manager.GetCurrent().DefaultProfile.Zones[0].Enabled);

        first.Name = original;
        first.Enabled = true;
        Assert.False(editor.IsDirty);
        Assert.False(editor.ApplyChangesCommand.CanExecute(null));
    }

    [Fact]
    public async Task CreationFindsOpenSpaceAndKeepsNamesAndIdsUnique()
    {
        await using var fixture = new Fixture();
        var editor = fixture.Editor;
        var original = editor.Zones.Select(zone => zone.Geometry).ToArray();
        editor.AddZoneCommand.Execute(null);
        var first = Assert.IsType<EditableZone>(editor.SelectedZone);
        editor.AddZoneCommand.Execute(null);
        var second = Assert.IsType<EditableZone>(editor.SelectedZone);
        Assert.NotEqual(first.Name, second.Name);
        Assert.NotEqual(first.Geometry.Id, second.Geometry.Id);
        Assert.True(ZoneEditorGeometry.IsValid(first.Geometry, first.Geometry));
        Assert.DoesNotContain(original, zone => ZoneEditorGeometry.Overlaps(zone, first.Geometry));
        Assert.False(ZoneEditorGeometry.Overlaps(first.Geometry, second.Geometry));
        Assert.Equal(original, editor.Zones.Take(original.Length).Select(zone => zone.Geometry));
    }

    [Fact]
    public async Task FullSurfacePreservesTheDraft()
    {
        var config = PadXConfiguration.CreateDefault();
        await using var fixture = new Fixture(config with
        {
            DefaultProfile = config.DefaultProfile with { Zones = [new(new("full", 0, 0, 1, 1), "Full", [])] }
        });
        var editor = fixture.Editor;
        editor.AddZoneCommand.Execute(null);

        Assert.Single(editor.Zones);
        Assert.False(editor.SelectedZoneOverlaps);
        Assert.Contains("full", editor.Message);
        Assert.False(editor.ApplyChangesCommand.CanExecute(null));
    }

    [Fact]
    public async Task PointerAndNumericEditsStopAtTheNeighbor()
    {
        await using var fixture = new Fixture();
        var editor = fixture.Editor;
        var left = editor.Zones[0];
        var right = editor.Zones[1];
        Assert.True(editor.BeginPointerEdit(left, ZoneEdges.None));
        editor.UpdatePointerEdit(1, 0);
        editor.EndPointerEdit(true);
        Assert.Equal(right.Geometry.X, left.Geometry.X + left.Geometry.Width, 10);
        Assert.False(editor.SelectedZoneOverlaps);
        left.X = "0";
        left.Width = "1";
        Assert.Equal(right.Geometry.X, left.Geometry.Width, 10);
        Assert.False(editor.SelectedZoneOverlaps);
    }

    [Fact]
    public void FastDragsAndCornerResizesRespectThinNeighbors()
    {
        var start = new Zone("move", .1, .1, .1, .1);
        Zone[] edges = [new("wall", .3, 0, .02, 1), new("floor", 0, .5, 1, .02)];
        foreach (var goal in new[] { ZoneEditorGeometry.Move(start, .7, .7),
            ZoneEditorGeometry.Resize(start, ZoneEdges.Right | ZoneEdges.Bottom, .7, .7) })
        {
            var result = ZoneEditorGeometry.Constrain(start, goal, edges);
            Assert.Equal(.3, result.X + result.Width, 10);
            Assert.Equal(.5, result.Y + result.Height, 10);
            Assert.DoesNotContain(edges, edge => ZoneEditorGeometry.Overlaps(result, edge));
        }
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-1")]
    [InlineData("0.001")]
    [InlineData("1.01")]
    [InlineData("text")]
    public async Task InvalidNumericInputSurvivesSelectionAndBlocksApply(string input)
    {
        await using var fixture = new Fixture();
        var editor = fixture.Editor;
        var first = editor.Zones[0];
        var original = first.Geometry;
        first.Width = double.TryParse(input, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)
            ? number.ToString(CultureInfo.CurrentCulture) : input;
        var raw = first.Width;
        editor.SelectedZone = editor.Zones[1];
        editor.SelectedZone = first;

        Assert.Equal(raw, first.Width);
        Assert.Equal(original, first.Geometry);
        Assert.NotNull(first.GeometryError);
        Assert.True(editor.IsDirty);
        Assert.False(editor.ApplyChangesCommand.CanExecute(null));
        await editor.ApplyChangesCommand.ExecuteAsync(null);
        Assert.Equal(original, fixture.Manager.GetCurrent().DefaultProfile.Zones[0].Geometry);
    }

    [Fact]
    public async Task PointerPreviewMovesTheSelectedZoneAndCancelRestoresTheDraft()
    {
        await using var fixture = new Fixture();
        var editor = fixture.Editor;
        var second = editor.Zones[1];
        var original = second.Geometry;

        Assert.True(editor.BeginPointerEdit(second, ZoneEdges.None));
        editor.UpdatePointerEdit(-.25, 0);
        Assert.Same(second, editor.SelectedZone);
        Assert.Equal(original.X - .25, double.Parse(second.X, CultureInfo.CurrentCulture), 9);
        Assert.Equal(original.Width, second.Geometry.Width);
        Assert.Equal(original, fixture.Manager.GetCurrent().DefaultProfile.Zones[1].Geometry);
        Assert.False(editor.ApplyChangesCommand.CanExecute(null));
        editor.EndPointerEdit(commit: false);
        Assert.Equal(original, second.Geometry);
        Assert.False(editor.IsDirty);

        Assert.True(editor.BeginPointerEdit(second, ZoneEdges.Left | ZoneEdges.Top));
        editor.UpdatePointerEdit(-.1, .15);
        editor.EndPointerEdit(commit: true);
        Assert.Equal(original.Width + .1, second.Geometry.Width, 9);
        Assert.Equal(.15, second.Geometry.Y, 9);
        Assert.True(editor.IsDirty);
    }

    [Theory]
    [InlineData(-3, -3, 0, 0)]
    [InlineData(3, 3, .7, .6)]
    [InlineData(.1, -.1, .3, .2)]
    public void MovingClampsEachAxisWithoutChangingSize(double dx, double dy, double x, double y)
    {
        var zone = new Zone("test", .2, .3, .3, .4);
        var moved = ZoneEditorGeometry.Move(zone, dx, dy);
        Assert.Equal(x, moved.X, 9);
        Assert.Equal(y, moved.Y, 9);
        Assert.Equal(zone.Width, moved.Width);
        Assert.Equal(zone.Height, moved.Height);
        Assert.True(ZoneEditorGeometry.IsValid(moved, zone));
    }

    [Fact]
    public void ResizingClampsCornersAndEnforcesTheMinimum()
    {
        var start = new Zone("test", .2, .3, .4, .5);
        var shrunk = ZoneEditorGeometry.Resize(start, ZoneEdges.Left | ZoneEdges.Bottom, 3, -3);
        Assert.Equal(.02, shrunk.Width, 9);
        Assert.Equal(.02, shrunk.Height, 9);
        Assert.Equal(.6, shrunk.X + shrunk.Width, 9);
        Assert.Equal(.3, shrunk.Y, 9);
        Assert.True(ZoneEditorGeometry.IsValid(shrunk, start));

        var grown = ZoneEditorGeometry.Resize(start, ZoneEdges.Top | ZoneEdges.Right, 3, -3);
        Assert.Equal(.2, grown.X, 9);
        Assert.Equal(0, grown.Y);
        Assert.Equal(1, grown.X + grown.Width, 9);
        Assert.Equal(.8, grown.Height, 9);
        Assert.True(ZoneEditorGeometry.IsValid(grown, start));
    }

    [Fact]
    public void PreviewCanMoveExistingSmallerZonesWithoutEnlargingThem()
    {
        var start = new Zone("tiny", .1, .1, .01, .015);
        var moved = ZoneEditorGeometry.Move(start, 2, 2);
        Assert.Equal(start.Width, moved.Width);
        Assert.Equal(start.Height, moved.Height);
        Assert.True(ZoneEditorGeometry.IsValid(moved, start));
    }

    [Fact]
    public void PlacementUsesSmallerRectanglesWhenOnlyNarrowSpaceRemains()
    {
        var existing = new Zone("large", 0, 0, .94, 1);
        var created = ZoneEditorGeometry.FindPlacement("new", [existing]);

        Assert.NotNull(created);
        Assert.False(ZoneEditorGeometry.Overlaps(existing, created));
        Assert.Equal(.94, created.X, 9);
        Assert.Equal(ZoneEditorGeometry.MinimumSize, created.Width, 9);
        Assert.True(ZoneEditorGeometry.IsValid(created, created));
    }

    [Fact]
    public async Task DeletionRequiresConsentAndSelectsRemainingZoneThenEmptyState()
    {
        await using var fixture = new Fixture();
        var editor = fixture.Editor;
        var first = editor.Zones[0];
        var second = editor.Zones[1];

        fixture.Confirmation.Accept = false;
        editor.DeleteZoneCommand.Execute(null);
        Assert.Same(first, editor.SelectedZone);
        Assert.Equal(2, editor.Zones.Count);

        fixture.Confirmation.Accept = true;
        editor.DeleteZoneCommand.Execute(null);
        Assert.Same(second, editor.SelectedZone);
        Assert.Same(second, Assert.Single(editor.Zones));
        editor.DeleteZoneCommand.Execute(null);
        Assert.False(editor.HasZones);
        Assert.Null(editor.SelectedZone);
        Assert.False(editor.DeleteZoneCommand.CanExecute(null));
        Assert.Equal(2, fixture.Manager.GetCurrent().DefaultProfile.Zones.Count);
    }

    [Fact]
    public async Task ResetConfirmsAndLoadsActiveSnapshotWithoutApplyingEdits()
    {
        await using var fixture = new Fixture();
        var editor = fixture.Editor;
        var original = fixture.Manager.GetCurrent();
        editor.Zones[0].Name = "Draft name";
        fixture.Confirmation.Accept = false;
        editor.LoadActiveLayoutCommand.Execute(null);
        Assert.True(editor.IsDirty);
        fixture.Confirmation.Accept = true;
        editor.LoadActiveLayoutCommand.Execute(null);

        Assert.Same(original, fixture.Manager.GetCurrent());
        Assert.Equal(original.DefaultProfile.Zones[0].DisplayName, editor.Zones[0].Name);
        Assert.False(editor.IsDirty);
    }

    [Fact]
    public async Task ResetCancelsPointerCaptureAndRebuildsAllZonesFromTheLatestAppliedSnapshot()
    {
        await using var fixture = new Fixture();
        var editor = fixture.Editor;
        var original = fixture.Manager.GetCurrent();

        editor.Zones[0].Name = "Discarded name";
        editor.Zones[0].Enabled = false;
        Assert.True(editor.BeginPointerEdit(editor.Zones[0], ZoneEdges.Right));
        editor.UpdatePointerEdit(.05, 0);
        editor.EndPointerEdit(commit: true);
        editor.Zones[0].Width = "invalid";
        Assert.NotEmpty(editor.Errors);
        editor.SelectedZone = editor.Zones[1];
        editor.DeleteZoneCommand.Execute(null);
        editor.AddZoneCommand.Execute(null);
        Assert.True(editor.BeginPointerEdit(editor.Zones[^1], ZoneEdges.None));
        editor.UpdatePointerEdit(0, .1);
        var discardedPointer = 0;
        editor.PointerEditDiscarded += () => discardedPointer++;

        fixture.Confirmation.Accept = false;
        Assert.True(editor.LoadActiveLayoutCommand.CanExecute(null));
        editor.LoadActiveLayoutCommand.Execute(null);
        Assert.Equal(0, discardedPointer);
        Assert.True(editor.IsDirty);

        var external = original with { DefaultProfile = original.DefaultProfile with
        {
            Zones = [original.DefaultProfile.Zones[1] with { DisplayName = "Latest", Enabled = false },
                original.DefaultProfile.Zones[0]]
        } };
        Assert.Equal(ConfigurationStatus.Success, fixture.Manager.Apply(external).Status);
        var applied = fixture.Manager.GetCurrent();
        fixture.Confirmation.Accept = true;
        editor.LoadActiveLayoutCommand.Execute(null);
        fixture.Dispatcher.Drain();

        Assert.Equal(1, discardedPointer);
        Assert.Same(applied, fixture.Manager.GetCurrent());
        Assert.Equal(applied.DefaultProfile.Zones.ToArray(), editor.Zones.Select(zone => zone.Snapshot()).ToArray());
        Assert.Same(editor.Zones[0], editor.SelectedZone);
        Assert.Empty(editor.Errors);
        Assert.False(editor.IsDirty);
        Assert.False(editor.HasConflict);
        Assert.False(editor.ApplyChangesCommand.CanExecute(null));
        Assert.False(File.Exists(fixture.Storage.PrimaryPath));
    }

    [Fact]
    public async Task ApplyPersistsOnlyAppliedZonesAndPreservesOtherProfilesAndBindings()
    {
        var config = PadXConfiguration.CreateDefault();
        var app = new ProfileConfiguration("app", "Editor", []) { ApplicationRules = [new("editor.exe")] };
        await using var fixture = new Fixture(config with { ApplicationProfiles = [app] });
        var editor = fixture.Editor;
        var initial = fixture.Manager.GetCurrent();
        editor.Zones[0].Name = "Applied";
        await editor.ApplyChangesCommand.ExecuteAsync(null);
        fixture.Dispatcher.Drain();
        Assert.Equal("Applied", fixture.Manager.GetCurrent().DefaultProfile.Zones[0].DisplayName);
        Assert.Equal(initial.ApplicationProfiles[0].ApplicationRules[0],
            fixture.Manager.GetCurrent().ApplicationProfiles[0].ApplicationRules[0]);
        Assert.Equal(initial.DefaultProfile.Zones[0].Bindings[0],
            fixture.Manager.GetCurrent().DefaultProfile.Zones[0].Bindings[0]);
        Assert.True(File.Exists(fixture.Storage.PrimaryPath));

        editor.Zones[0].Name = "Unapplied";
        var saved = await fixture.Service.LoadAsync();
        Assert.Equal("Applied", saved.Configuration?.DefaultProfile.Zones[0].DisplayName);
        Assert.Equal("Unapplied", editor.Zones[0].Name);
        Assert.True(editor.IsDirty);
    }

    [Fact]
    public async Task ManagerValidationRejectsInvalidNameAndEngineFailureRetainsTheDraft()
    {
        await using var fixture = new Fixture();
        var editor = fixture.Editor;
        editor.Zones[0].Name = "";
        Assert.Contains(editor.Errors, error => error.Path == "$.defaultProfile.zones[0].displayName");
        Assert.False(editor.ApplyChangesCommand.CanExecute(null));
        editor.Zones[0].Name = "Retained";
        fixture.Engine.Shutdown();

        await editor.ApplyChangesCommand.ExecuteAsync(null);

        Assert.Contains("shut down", editor.Message);
        Assert.True(editor.IsDirty);
        Assert.Equal("Retained", editor.Zones[0].Name);
        Assert.NotEqual("Retained", fixture.Manager.GetCurrent().DefaultProfile.Zones[0].DisplayName);
    }

    [Fact]
    public async Task ExternalApplyBeforeTheUiReceivesNotificationStillBlocksStaleDraft()
    {
        await using var fixture = new Fixture();
        var editor = fixture.Editor;
        editor.Zones[0].Name = "Local draft";
        var current = fixture.Manager.GetCurrent();
        var next = current with { DefaultProfile = current.DefaultProfile with { DisplayName = "Externally updated" } };
        Assert.Equal(ConfigurationStatus.Success, fixture.Manager.Apply(next).Status);

        await editor.ApplyChangesCommand.ExecuteAsync(null);
        fixture.Dispatcher.Drain();

        Assert.True(editor.HasConflict);
        Assert.Equal("Local draft", editor.Zones[0].Name);
        Assert.Equal("Externally updated", fixture.Manager.GetCurrent().DefaultProfile.DisplayName);
        Assert.False(editor.ApplyChangesCommand.CanExecute(null));
        editor.LoadActiveLayoutCommand.Execute(null);
        Assert.False(editor.HasConflict);
        Assert.Contains("Externally updated", editor.ProfileLabel);
    }

    [Fact]
    public async Task ConditionalSaveRejectsASupersededSnapshotAndDoesNotWriteAFile()
    {
        await using var fixture = new Fixture();
        var old = fixture.Manager.GetCurrent();
        Assert.Equal(ConfigurationStatus.Success, fixture.Manager.RestoreDefaults().Status);

        var result = await fixture.Manager.SaveIfCurrentAsync(old);

        Assert.Equal(ConfigurationStatus.Conflict, result.Status);
        Assert.False(File.Exists(fixture.Storage.PrimaryPath));
    }

    [Fact]
    public async Task SaveFailureKeepsTheAppliedSnapshotAndUnappliedDraftSeparate()
    {
        await using var fixture = new Fixture();
        var editor = fixture.Editor;
        editor.Zones[0].Name = "Applied";
        await editor.ApplyChangesCommand.ExecuteAsync(null);
        editor.Zones[0].Name = "Draft";
        const string unsupported = """{"schemaVersion":99}""";
        await File.WriteAllTextAsync(fixture.Storage.PrimaryPath, unsupported);

        await editor.ApplyChangesCommand.ExecuteAsync(null);

        Assert.Contains("unsupported", editor.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Applied", fixture.Manager.GetCurrent().DefaultProfile.Zones[0].DisplayName);
        Assert.Equal("Draft", editor.Zones[0].Name);
        Assert.True(editor.ApplyChangesCommand.CanExecute(null));
        Assert.Equal(unsupported, await File.ReadAllTextAsync(fixture.Storage.PrimaryPath));
    }

    [Fact]
    public async Task FactoryRestoreAfterApplyAndSaveOnlyChangesTheDraftUntilAppliedAndSavedAgain()
    {
        var factory = PadXConfiguration.CreateDefault();
        var profile = new ProfileConfiguration("sample", "Sample", []) { ApplicationRules = [new("sample.exe")] };
        var leftVolume = new GestureBinding(GestureKind.Slide, new("volume")) { Direction = GestureDirection.Up };
        var start = factory with
        {
            Global = factory.Global with { StartInPracticeMode = true },
            ApplicationProfiles = [profile],
            DefaultProfile = factory.DefaultProfile with
            {
                Zones = [factory.DefaultProfile.Zones[0] with { Bindings = [leftVolume] }, factory.DefaultProfile.Zones[1]]
            }
        };
        await using var fixture = new Fixture(start);
        var editor = fixture.Editor;
        editor.Zones[0].Name = "Custom";
        editor.Zones[0].Enabled = false;
        editor.Zones[0].Width = 0.25.ToString(CultureInfo.CurrentCulture);
        editor.SelectedZone = editor.Zones[1];
        editor.DeleteZoneCommand.Execute(null);
        editor.AddZoneCommand.Execute(null);
        await editor.ApplyChangesCommand.ExecuteAsync(null);
        var customized = fixture.Manager.GetCurrent();

        editor.RestoreDefaultZonesCommand.Execute(null);

        Assert.True(editor.IsDirty);
        Assert.Empty(editor.Errors);
        Assert.Same(customized, fixture.Manager.GetCurrent());
        Assert.Equal("Custom", (await fixture.Service.LoadAsync()).Configuration!.DefaultProfile.Zones[0].DisplayName);
        Assert.Equal(factory.DefaultProfile.Zones.Select(zone => zone.Geometry), editor.Zones.Select(zone => zone.Geometry));
        Assert.Equal(factory.DefaultProfile.Zones.Select(zone => zone.DisplayName), editor.Zones.Select(zone => zone.Name));
        Assert.All(editor.Zones, zone => Assert.True(zone.Enabled));
        Assert.Equal(leftVolume, Assert.Single(editor.Zones[0].Snapshot().Bindings));
        Assert.Equal("volume", Assert.Single(editor.Zones[1].Snapshot().Bindings).Action.Type);
        await editor.ApplyChangesCommand.ExecuteAsync(null);
        Assert.Equal(ConfigurationStatus.Success, (await fixture.Manager.ReloadAsync()).Status);
        fixture.Dispatcher.Drain();
        var restored = fixture.Manager.GetCurrent();
        Assert.Equal(factory.DefaultProfile.Zones.Select(zone => zone.Geometry), restored.DefaultProfile.Zones.Select(zone => zone.Geometry));
        Assert.True(restored.Global.StartInPracticeMode);
        Assert.Equal("sample.exe", Assert.Single(Assert.Single(restored.ApplicationProfiles).ApplicationRules).ProcessName);
        Assert.False(editor.IsDirty);
    }

    [Fact]
    public async Task FactoryRestoreCanBeDeclinedAndDoesNotReplaceDirtyDraftAfterExternalUpdate()
    {
        await using var fixture = new Fixture();
        var editor = fixture.Editor;
        var draftZone = editor.Zones[0];
        draftZone.Name = "My draft";
        fixture.Confirmation.Accept = false;
        editor.RestoreDefaultZonesCommand.Execute(null);
        Assert.Same(draftZone, editor.Zones[0]);
        fixture.Confirmation.Accept = true;
        fixture.Confirmation.OnConfirm = () => fixture.Manager.RestoreDefaults();
        editor.RestoreDefaultZonesCommand.Execute(null);
        fixture.Dispatcher.Drain();
        Assert.True(editor.HasConflict);
        Assert.Equal("My draft", editor.Zones[0].Name);
        Assert.False(editor.RestoreDefaultZonesCommand.CanExecute(null));
        Assert.False(File.Exists(fixture.Storage.PrimaryPath));
    }

    [Fact]
    public async Task FactoryRestoreRecoversAppliedAssignmentsFromAZoneDeletedOnlyInTheDraft()
    {
        var initial = PadXConfiguration.CreateDefault();
        var shared = new GestureBinding(GestureKind.Slide, new("volume"));
        var directional = shared with { Direction = GestureDirection.Left };
        var left = initial.DefaultProfile.Zones[0];
        await using var fixture = new Fixture(initial with
        {
            DefaultProfile = initial.DefaultProfile with
            {
                Zones = [left with { Geometry = left.Geometry with { Width = .5, Height = .2 },
                    Bindings = [shared, directional] }, initial.DefaultProfile.Zones[1]]
            }
        });
        var editor = fixture.Editor;
        editor.DeleteZoneCommand.Execute(null);
        editor.RestoreDefaultZonesCommand.Execute(null);

        Assert.Equal(left.Geometry, editor.Zones[0].Geometry);
        Assert.Equal(shared, Assert.Single(editor.Zones[0].Snapshot().Bindings));
        Assert.Empty(editor.Errors);
        Assert.Contains("1 direction-specific", fixture.Confirmation.LastMessage);
        Assert.Equal(2, fixture.Manager.GetCurrent().DefaultProfile.Zones[0].Bindings.Count);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("padx-zones-");
        private readonly SlideActionRunner runner = new(_ => throw new InvalidOperationException(), _ => { });
        public FileConfigurationStorage Storage { get; }
        public ConfigurationService Service { get; }
        public PadXEngine Engine { get; }
        public IPadXConfigurationManager Manager { get; }
        public ZoneEditorViewModel Editor { get; }
        public TestConfirmation Confirmation { get; } = new();
        public TestDispatcher Dispatcher { get; } = new();

        public Fixture(PadXConfiguration? configuration = null)
        {
            Storage = new(directory.FullName);
            Service = new(Storage);
            Engine = new(configuration ?? PadXConfiguration.CreateDefault(), runner);
            Manager = new PadXConfigurationManager(Service, Engine);
            Editor = new(Manager, Dispatcher, Confirmation);
        }

        public async ValueTask DisposeAsync()
        {
            Editor.Dispose();
            Engine.Shutdown();
            await runner.DisposeAsync();
            directory.Delete(recursive: true);
        }
    }

    private sealed class TestConfirmation : IZoneEditorConfirmation
    {
        public bool Accept { get; set; } = true;
        public Action? OnConfirm { get; set; }
        public string LastMessage { get; private set; } = "";
        public bool Confirm(string title, string message)
        {
            LastMessage = message;
            OnConfirm?.Invoke();
            return Accept;
        }
    }

    private sealed class TestDispatcher : IUiDispatcher
    {
        private readonly ConcurrentQueue<Action> pending = new();
        public void Post(Action action) => pending.Enqueue(action);
        public Task InvokeAsync(Action action, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            action();
            return Task.CompletedTask;
        }

        public void Drain()
        {
            while (pending.TryDequeue(out var action))
                action();
        }
    }
}
