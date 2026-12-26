using System.Collections.Concurrent;
using PadX.App.Navigation;
using PadX.App.Services;
using PadX.App.ViewModels;
using PadX.Core;
using PadX.Core.Configuration;
using Xunit;

namespace PadX.App.Tests;

public sealed class DesktopPresentationTests
{
    [Fact]
    public void NavigationSelectsEachRegisteredPageAndKeepsItsInstanceWhenRevisited()
    {
        using var dashboard = new DashboardViewModel(new FakeConfigurationManager(), new TestDispatcher());
        using var zones = CreateZoneEditor();
        using var gestures = CreateGesturesEditor();
        using var profiles = CreateProfileEditor();
        using var settings = CreateSettingsEditor();
        var navigation = new ShellNavigation(dashboard, zones, gestures, profiles, settings);
        var selectedPages = new List<object>();
        navigation.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(navigation.Selected))
                selectedPages.Add(navigation.Selected.Page);
        };

        Assert.Same(dashboard, navigation.Selected.Page);
        foreach (var destination in navigation.Destinations.Skip(1))
            navigation.Selected = destination;
        navigation.Selected = navigation.Destinations[0];
        navigation.Selected = navigation.Destinations[0];

        Assert.Equal(new object[] { zones, gestures, profiles, settings, dashboard }, selectedPages);
    }

    [Fact]
    public void NavigationRejectsUnregisteredSelections()
    {
        using var dashboard = new DashboardViewModel(new FakeConfigurationManager(), new TestDispatcher());
        using var editor = CreateZoneEditor();
        using var gestures = CreateGesturesEditor();
        using var settings = CreateSettingsEditor();
        using var profiles = CreateProfileEditor();
        var navigation = new ShellNavigation(dashboard, editor, gestures, profiles, settings);
        var selected = navigation.Selected;
        var notifications = 0;
        navigation.PropertyChanged += (_, _) => notifications++;
        navigation.Selected = new("External", "", new object());

        Assert.Same(selected, navigation.Selected);
        Assert.Equal(0, notifications);
    }

    [Fact]
    public void DashboardZoneEditorCommandSelectsTheSameDestinationAsTheSidebar()
    {
        using var dashboard = new DashboardViewModel(new FakeConfigurationManager(), new TestDispatcher());
        using var editor = CreateZoneEditor();
        using var gestures = CreateGesturesEditor();
        using var settings = CreateSettingsEditor();
        using var profiles = CreateProfileEditor();
        var navigation = new ShellNavigation(dashboard, editor, gestures, profiles, settings);

        navigation.OpenZoneEditorCommand.Execute(null);

        Assert.Same(editor, navigation.Selected.Page);
    }

    [Fact]
    public async Task DashboardWaitsForLoadAndPresentsTheManagersCurrentSnapshot()
    {
        var pending = new TaskCompletionSource<ConfigurationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var manager = new FakeConfigurationManager { Reload = _ => pending.Task };
        var dispatcher = new TestDispatcher();
        using var dashboard = new DashboardViewModel(manager, dispatcher);
        var loading = dashboard.InitializeAsync(CancellationToken.None);

        Assert.False(loading.IsCompleted);
        Assert.Equal("Loading", dashboard.Configuration.Status);
        Assert.Null(dashboard.Configuration.Summary);

        manager.Current = ConfigWithCounts();
        pending.SetResult(new(ConfigurationStatus.Success, PadXConfiguration.CreateDefault(), []));
        await loading;

        Assert.Equal(1, dispatcher.Invocations);
        Assert.Equal("Loaded", dashboard.Configuration.Status);
        Assert.False(dashboard.Configuration.HasError);
        Assert.Equal(new ConfigurationSummary("Desk layout", 2, 1, 2, 2, 2), dashboard.Configuration.Summary);
        Assert.Equal("Desk layout", dashboard.Preview.ProfileName);
        Assert.Single(dashboard.Preview.Zones);
    }

    [Fact]
    public async Task DashboardLoadsPersistedConfigurationThroughTheRealManager()
    {
        var directory = Directory.CreateTempSubdirectory("padx-dashboard-");
        try
        {
            var service = new ConfigurationService(new FileConfigurationStorage(directory.FullName));
            Assert.Equal(ConfigurationStatus.Success, (await service.SaveAsync(ConfigWithCounts())).Status);
            await using var runner = new SlideActionRunner(_ => throw new InvalidOperationException(), _ => { });
            var engine = new PadXEngine(PadXConfiguration.CreateDefault(), runner);
            var manager = new PadXConfigurationManager(service, engine);
            using var dashboard = new DashboardViewModel(manager, new TestDispatcher());

            await dashboard.InitializeAsync(CancellationToken.None);

            Assert.Equal("Loaded", dashboard.Configuration.Status);
            Assert.Equal(new ConfigurationSummary("Desk layout", 2, 1, 2, 2, 2), dashboard.Configuration.Summary);
            Assert.Equal("Desk layout", manager.GetCurrent().DefaultProfile.DisplayName);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(ConfigurationStatus.NotFound, "Built-in defaults", false)]
    [InlineData(ConfigurationStatus.Recovered, "Recovered from backup", false)]
    [InlineData(ConfigurationStatus.UnsupportedSchemaVersion, "Could not load configuration", true)]
    [InlineData(ConfigurationStatus.AccessDenied, "Could not load configuration", true)]
    [InlineData(ConfigurationStatus.Conflict, "Current configuration retained", true)]
    public async Task StoreResultsPreserveTheRealConfigurationSummary(ConfigurationStatus status, string label,
        bool hasError)
    {
        var manager = new FakeConfigurationManager
        {
            Current = ConfigWithCounts(),
            Reload = _ => Task.FromResult(new ConfigurationResult(status, null, [new("settings.json", "$", "Store detail")]))
        };
        using var dashboard = new DashboardViewModel(manager, new TestDispatcher());

        await dashboard.InitializeAsync(CancellationToken.None);

        Assert.Equal(label, dashboard.Configuration.Status);
        Assert.Equal(hasError, dashboard.Configuration.HasError);
        Assert.Equal(2, dashboard.Configuration.Summary?.ApplicationProfiles);
        if (hasError)
            Assert.Equal("Store detail", dashboard.Configuration.Detail);
    }

    [Fact]
    public async Task UnexpectedLoadErrorPreservesTheCurrentSummaryAndShowsAnError()
    {
        var manager = new FakeConfigurationManager
        {
            Current = ConfigWithCounts(),
            Reload = _ => throw new IOException("Read failed")
        };
        using var dashboard = new DashboardViewModel(manager, new TestDispatcher());

        await dashboard.InitializeAsync(CancellationToken.None);

        Assert.True(dashboard.Configuration.HasError);
        Assert.Equal("Read failed", dashboard.Configuration.Detail);
        Assert.Equal(1, dashboard.Configuration.Summary?.DefaultZones);
        Assert.Single(dashboard.Preview.Zones);
    }

    [Fact]
    public async Task EmptySavedConfigurationDoesNotCreatePreviewZones()
    {
        var defaults = PadXConfiguration.CreateDefault();
        var manager = new FakeConfigurationManager
        {
            Current = defaults with { DefaultProfile = defaults.DefaultProfile with { Zones = [] } }
        };
        using var dashboard = new DashboardViewModel(manager, new TestDispatcher());

        await dashboard.InitializeAsync(CancellationToken.None);

        Assert.Equal("Loaded", dashboard.Configuration.Status);
        Assert.Equal(0, dashboard.Configuration.Summary?.ConfiguredZones);
        Assert.True(dashboard.Preview.HasSnapshot);
        Assert.False(dashboard.Preview.HasZones);
        Assert.Contains("Zone Editor", dashboard.Preview.EmptyMessage);
    }

    [Fact]
    public async Task ConfigurationNotificationsDispatchAndRereadTheLatestSnapshot()
    {
        var manager = new FakeConfigurationManager();
        var dispatcher = new TestDispatcher();
        using var dashboard = new DashboardViewModel(manager, dispatcher);
        await dashboard.InitializeAsync(CancellationToken.None);
        dashboard.Preview.SelectedZone = dashboard.Preview.Zones[0];

        var outdated = manager.Current;
        await Task.Run(() => manager.Notify(outdated));
        var updated = ConfigWithCounts();
        var updatedZone = updated.DefaultProfile.Zones[0] with { Enabled = false, DisplayName = "Disabled test zone" };
        manager.Current = updated with { DefaultProfile = updated.DefaultProfile with { Zones = [updatedZone] } };
        Assert.Equal(0, dashboard.Configuration.Summary?.ApplicationProfiles);
        Assert.True(dashboard.Preview.SelectedZone.Enabled);
        dispatcher.RunPostedCallbacks();

        Assert.Equal(2, dashboard.Configuration.Summary?.ApplicationProfiles);
        Assert.Equal(2, dashboard.Configuration.Summary?.ConfiguredZones);
        Assert.Equal(1, dashboard.Configuration.Summary?.EnabledZones);
        Assert.Equal("Desk layout", dashboard.Configuration.Summary?.DefaultProfile);
        Assert.Equal("Disabled test zone", dashboard.Preview.SelectedZone?.Name);
        Assert.False(dashboard.Preview.SelectedZone?.Enabled);
    }

    [Fact]
    public async Task DisposalUnsubscribesAndIgnoresAlreadyQueuedRefreshes()
    {
        var manager = new FakeConfigurationManager();
        var dispatcher = new TestDispatcher();
        using var dashboard = new DashboardViewModel(manager, dispatcher);
        await dashboard.InitializeAsync(CancellationToken.None);
        var original = dashboard.Configuration;

        manager.Notify(manager.Current);
        dashboard.Dispose();
        manager.Current = ConfigWithCounts();
        manager.Notify(manager.Current);

        Assert.Equal(0, manager.Subscribers);
        Assert.Equal(1, dispatcher.Pending);
        dispatcher.RunPostedCallbacks();
        Assert.Same(original, dashboard.Configuration);
    }

    [Fact]
    public async Task CancelledStartupDoesNotPublishAnError()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var manager = new FakeConfigurationManager
        {
            Reload = async token =>
            {
                entered.SetResult();
                await Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, token);
                throw new InvalidOperationException("The load should be cancelled.");
            }
        };
        var dispatcher = new TestDispatcher();
        using var dashboard = new DashboardViewModel(manager, dispatcher);
        using var lifetime = new CancellationTokenSource();
        var loading = dashboard.InitializeAsync(lifetime.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        lifetime.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loading);
        Assert.Equal(0, dispatcher.Invocations);
        Assert.False(dashboard.Configuration.HasError);
    }


    private static SettingsViewModel CreateSettingsEditor() =>
        new(new FakeConfigurationManager(), new TestDispatcher(), new DeclineConfirmation());

    private static GesturesViewModel CreateGesturesEditor() =>
        new(new FakeConfigurationManager(), new TestDispatcher(), new DeclineConfirmation(), new LevelActionRegistry([]));

    private static ApplicationProfilesViewModel CreateProfileEditor() =>
        new(new FakeConfigurationManager(), new TestDispatcher(), new DeclineConfirmation());

    private static ZoneEditorViewModel CreateZoneEditor() =>
        new(new FakeConfigurationManager(), new TestDispatcher(), new DeclineConfirmation());

    private sealed class DeclineConfirmation : IZoneEditorConfirmation
    {
        public bool Confirm(string title, string message) => false;
    }

    private static PadXConfiguration ConfigWithCounts()
    {
        var defaults = PadXConfiguration.CreateDefault();
        var zones = new[] { defaults.DefaultProfile.Zones[0] };
        return defaults with
        {
            DefaultProfile = defaults.DefaultProfile with { DisplayName = "Desk layout", Zones = zones },
            ApplicationProfiles =
            [
                new("editor", "Editor", zones) { ApplicationRules = [new("editor.exe")] },
                new("terminal", "Terminal", []) { ApplicationRules = [new("terminal.exe")], Enabled = false }
            ]
        };
    }

    private sealed class TestDispatcher : IUiDispatcher
    {
        private readonly ConcurrentQueue<Action> pending = new();
        public int Pending => pending.Count;
        public int Invocations { get; private set; }

        public void Post(Action action) => pending.Enqueue(action);

        public Task InvokeAsync(Action action, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Invocations++;
            action();
            return Task.CompletedTask;
        }

        public void RunPostedCallbacks()
        {
            while (pending.TryDequeue(out var action))
                action();
        }
    }

    private sealed class FakeConfigurationManager : IPadXConfigurationManager
    {
        public PadXConfiguration Current { get; set; } = PadXConfiguration.CreateDefault();
        public Func<CancellationToken, Task<ConfigurationResult>>? Reload { get; init; }
        public event EventHandler<PadXConfiguration>? ConfigurationChanged;
        public int Subscribers => ConfigurationChanged?.GetInvocationList().Length ?? 0;

        public void Notify(PadXConfiguration configuration) => ConfigurationChanged?.Invoke(this, configuration);
        public PadXConfiguration GetCurrent() => Current;
        public Task<ConfigurationResult> ReloadAsync(CancellationToken cancellationToken = default) =>
            Reload?.Invoke(cancellationToken) ?? Task.FromResult(new ConfigurationResult(ConfigurationStatus.Success, Current, []));
        public IReadOnlyList<ConfigurationError> Validate(PadXConfiguration? configuration) =>
            ConfigurationValidator.Validate(configuration);
        public ConfigurationResult Apply(PadXConfiguration? configuration) => throw new NotSupportedException();
        public ConfigurationResult RestoreDefaults() => throw new NotSupportedException();
        public ConfigurationResult ApplyIfCurrent(PadXConfiguration? configuration, PadXConfiguration expected) =>
            throw new NotSupportedException();
        public Task<ConfigurationResult> ApplyAndSaveIfCurrentAsync(PadXConfiguration configuration,
            PadXConfiguration expected, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ConfigurationResult> SaveIfCurrentAsync(PadXConfiguration expected,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ConfigurationResult> SaveAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ConfigurationResult> ImportAsync(string filePath, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<ConfigurationResult> ExportAsync(string filePath, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
