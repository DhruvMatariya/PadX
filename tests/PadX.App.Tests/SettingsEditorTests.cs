using System.Collections.Concurrent;
using PadX.App.Services;
using PadX.App.ViewModels;
using PadX.Core;
using PadX.Core.Configuration;
using Xunit;

namespace PadX.App.Tests;

public sealed class SettingsEditorTests
{
    [Fact]
    public async Task GlobalApplySaveAndReaderLoadRetainProfilesAndOverrideDefaults()
    {
        await using var fixture = new Fixture();
        var editor = fixture.Editor;
        var original = fixture.Manager.GetCurrent();
        editor.Brightness = "610";
        editor.Volume = "720";
        editor.FeedbackEnabled = false;
        editor.FeedbackPosition = FeedbackPosition.TopCenter;
        editor.FeedbackTheme = FeedbackTheme.System;
        editor.Duration = "1500";
        editor.CursorLock = false;
        editor.PauseFullscreen = false;
        editor.Practice = true;
        editor.StartReader = false;
        editor.StartMinimized = true;
        Assert.True(editor.IsDirty);
        Assert.Same(original, fixture.Manager.GetCurrent());

        await editor.ApplySettingsCommand.ExecuteAsync(null);
        Assert.False(editor.IsDirty);
        Assert.Equal(ConfigurationStatus.Success, (await fixture.Service.LoadAsync()).Status);
        editor.Volume = "50"; // Later draft changes must not enter the persisted revision.
        var startup = await RuntimeConfiguration.LoadAsync(fixture.Service);
        var actual = startup.Configuration;
        Assert.Equal(ConfigurationStatus.Success, startup.StoreResult.Status);
        Assert.Equal(new SensitivityConfiguration(610, 720), actual.Global.Sensitivity);
        Assert.Equal(FeedbackPosition.TopCenter, actual.Global.Feedback.Position);
        Assert.Equal(FeedbackTheme.System, actual.Global.Feedback.Theme);
        Assert.Equal(1500, actual.Global.Feedback.DurationMilliseconds);
        Assert.False(actual.Global.Feedback.Enabled);
        Assert.False(actual.Global.CursorLock.Enabled);
        Assert.False(actual.Global.PauseInFullscreen);
        Assert.True(actual.Global.StartInPracticeMode);
        Assert.True(actual.Global.DisableReaderAutoStart);
        Assert.True(actual.Global.StartMinimized);
        Assert.Equal(original.DefaultProfile.Zones.Select(zone => zone.Geometry), actual.DefaultProfile.Zones.Select(zone => zone.Geometry));
        Assert.Equal(original.DefaultProfile.Zones[0].Bindings.ToArray(), actual.DefaultProfile.Zones[0].Bindings.ToArray());
        Assert.True(editor.IsDirty);

        var zone = actual.DefaultProfile.Zones[0];
        var resolver = new GestureBindingResolver(new LevelActionRegistry([new("brightness", _ => throw new InvalidOperationException(), true)]));
        var gesture = new GestureEvent("left", GestureKind.Slide, -.05) { Direction = GestureDirection.Up };
        var resolved = Assert.IsType<ResolvedBinding>(resolver.Resolve(actual, actual.DefaultProfile, zone, gesture));
        Assert.Equal(610, resolved.Sensitivity);
        Assert.False(resolved.Feedback.Enabled);
        Assert.False(resolved.LockCursor);
        var custom = zone with
        {
            Bindings = [zone.Bindings[0] with
            {
                Action = zone.Bindings[0].Action with { Sensitivity = 950, LockCursor = true },
                Feedback = new() { Enabled = true }
            }]
        };
        var profile = actual.DefaultProfile with { Zones = [custom] };
        resolved = Assert.IsType<ResolvedBinding>(resolver.Resolve(actual, profile, custom, gesture));
        Assert.Equal(950, resolved.Sensitivity);
        Assert.True(resolved.Feedback.Enabled);
        Assert.False(resolved.LockCursor); // Global switch gates every cursor-lock override.
    }

    [Theory]
    [InlineData(FeedbackTheme.Capsule)]
    [InlineData(FeedbackTheme.Spectrum)]
    public async Task SliderAndDirectNumberUseTheSameDraftAndNewWidgetStylesRoundTrip(FeedbackTheme theme)
    {
        await using var fixture = new Fixture();
        var editor = fixture.Editor;
        Assert.Equal(SensitivityConfiguration.BuiltInDefault, editor.BrightnessSlider);
        Assert.Empty(editor.Brightness);

        editor.BrightnessSlider = 850;
        Assert.Equal("850", editor.Brightness);
        editor.Brightness = "";
        Assert.Equal(SensitivityConfiguration.BuiltInDefault, editor.BrightnessSlider);
        Assert.Empty(editor.Brightness);

        editor.Volume = "2400";
        Assert.Equal(SettingsViewModel.SliderMaximum, editor.VolumeSlider);
        Assert.Equal("2400", editor.Volume);
        editor.FeedbackTheme = theme;
        await editor.ApplySettingsCommand.ExecuteAsync(null);

        var saved = (await fixture.Service.LoadAsync()).Configuration!;
        Assert.Equal(theme, saved.Global.Feedback.Theme);
        Assert.Null(saved.Global.Sensitivity.Brightness);
        Assert.Equal(2400, saved.Global.Sensitivity.Volume);
    }

    [Fact]
    public async Task WidgetLayoutPaletteAndPlacementAreSavedIndependentlyForEachAction()
    {
        await using var fixture = new Fixture();
        var editor = fixture.Editor;
        editor.ActiveWidgetLayout = WidgetLayout.Tile;
        editor.ActiveWidgetPalette = WidgetPalette.Lagoon;
        editor.WidgetAccent = "#88E5CE";
        editor.ActiveEffect = WidgetEffect.Glass;
        editor.EffectStrength = 78;
        editor.PlaceWidget(new WidgetAnchor(.25, .72), rotated: true, width: 210, height: 122);

        editor.WidgetAction = DefaultSlideConfiguration.Brightness;
        Assert.Equal(WidgetLayout.Card, editor.ActiveWidgetLayout);
        Assert.Equal(WidgetEffect.None, editor.ActiveEffect);
        editor.ActiveEffect = WidgetEffect.Radium;
        editor.EffectStrength = 101;
        Assert.False(editor.ApplySettingsCommand.CanExecute(null));
        editor.EffectStrength = 32;
        editor.ActiveWidgetLayout = WidgetLayout.Dial;
        editor.ActiveWidgetPalette = WidgetPalette.Ember;
        editor.WidgetInTray = true;
        editor.WidgetAccent = "#bad";
        Assert.False(editor.ApplySettingsCommand.CanExecute(null));
        editor.WidgetAccent = "";

        await editor.ApplySettingsCommand.ExecuteAsync(null);
        var saved = (await RuntimeConfiguration.LoadAsync(fixture.Service)).Configuration.Global.Feedback;
        Assert.Equal(new WidgetDesign
        {
            Effect = WidgetEffect.Glass, EffectStrength = 78,
            Layout = WidgetLayout.Tile, Palette = WidgetPalette.Lagoon, Accent = "#88E5CE", Anchor = new(.25, .72), Rotated = true, Width = 210, Height = 122
        }, saved.DesignFor(DefaultSlideConfiguration.Volume));
        Assert.Equal(new WidgetDesign
        {
            Effect = WidgetEffect.Radium, EffectStrength = 32,
            Layout = WidgetLayout.Dial, Palette = WidgetPalette.Ember, InTray = true
        }, saved.DesignFor(DefaultSlideConfiguration.Brightness));
    }

    [Fact]
    public async Task ValidationResetAndFactoryRestoreDoNotWriteTheStore()
    {
        await using var fixture = new Fixture();
        var editor = fixture.Editor;
        editor.Brightness = "NaN";
        editor.Duration = "0";
        Assert.True(editor.IsDirty);
        Assert.NotEmpty(editor.Errors);
        Assert.False(editor.ApplySettingsCommand.CanExecute(null));

        fixture.Confirm.Accept = false;
        editor.ResetDraftCommand.Execute(null);
        Assert.Equal("NaN", editor.Brightness);
        fixture.Confirm.Accept = true;
        editor.ResetDraftCommand.Execute(null);
        Assert.False(editor.IsDirty);
        Assert.Empty(editor.Errors);

        editor.Volume = "640";
        await editor.ApplySettingsCommand.ExecuteAsync(null);
        editor.RestoreDefaultsCommand.Execute(null);
        Assert.True(editor.IsDirty);
        Assert.Empty(editor.Volume);
        Assert.Equal(640, fixture.Manager.GetCurrent().Global.Sensitivity.Volume);
        Assert.Equal(640, (await fixture.Service.LoadAsync()).Configuration?.Global.Sensitivity.Volume);
    }

    [Fact]
    public async Task ExternalApplyCannotSilentlyReplaceOrBeOverwrittenByDirtySettings()
    {
        await using var fixture = new Fixture();
        var editor = fixture.Editor;
        editor.Volume = "650";
        var current = fixture.Manager.GetCurrent();
        fixture.Manager.Apply(current with { Global = current.Global with { StartMinimized = true } });
        await editor.ApplySettingsCommand.ExecuteAsync(null);
        fixture.Dispatcher.Drain();
        Assert.Equal("650", editor.Volume);
        Assert.False(editor.ApplySettingsCommand.CanExecute(null));
        editor.ResetDraftCommand.Execute(null);
        Assert.True(editor.StartMinimized);
        Assert.Empty(editor.Volume);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("padx-settings-");
        private readonly SlideActionRunner runner = new(_ => throw new InvalidOperationException(), _ => { });
        public ConfigurationService Service { get; }
        public IPadXConfigurationManager Manager { get; }
        public SettingsViewModel Editor { get; }
        public QueuedDispatcher Dispatcher { get; } = new();
        public Confirmation Confirm { get; } = new();

        public Fixture()
        {
            Service = new(new FileConfigurationStorage(directory.FullName));
            Manager = new PadXConfigurationManager(Service, new PadXEngine(PadXConfiguration.CreateDefault(), runner));
            Editor = new(Manager, Dispatcher, Confirm);
        }

        public async ValueTask DisposeAsync()
        {
            Editor.Dispose();
            await runner.DisposeAsync();
            directory.Delete(recursive: true);
        }
    }

    private sealed class Confirmation : IZoneEditorConfirmation
    {
        public bool Accept { get; set; } = true;
        public bool Confirm(string title, string message) => Accept;
    }

    private sealed class QueuedDispatcher : IUiDispatcher
    {
        private readonly ConcurrentQueue<Action> pending = new();
        public void Post(Action action) => pending.Enqueue(action);
        public Task InvokeAsync(Action action, CancellationToken cancellationToken) => throw new NotSupportedException();
        public void Drain()
        {
            while (pending.TryDequeue(out var action))
                action();
        }
    }
}
