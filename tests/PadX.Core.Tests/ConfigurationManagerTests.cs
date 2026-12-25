using System.Text.Json;
using PadX.Core.Configuration;
using Xunit;

namespace PadX.Core.Tests;

public sealed class ConfigurationManagerTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task ReadsEngineConfigurationAndAppliesAnIsolatedSnapshot()
    {
        await using var fixture = new Fixture();
        var original = fixture.Manager.GetCurrent();
        var rules = new[] { new ApplicationMatchRule("editor.exe") };
        var zones = original.DefaultProfile.Zones.ToArray();
        var bindings = zones[0].Bindings.ToArray();
        zones[0] = zones[0] with { Bindings = bindings };
        var applications = new[]
        {
            new ProfileConfiguration("editor", "Editor", zones) { ApplicationRules = rules }
        };
        var proposed = Named("Draft") with { ApplicationProfiles = applications };

        Assert.Same(original, fixture.Manager.GetCurrent());
        Assert.Empty(fixture.Manager.Validate(proposed));
        var result = fixture.Manager.Apply(proposed);
        Assert.Equal(ConfigurationStatus.Success, result.Status);
        Assert.Same(result.Configuration, fixture.Manager.GetCurrent());
        Assert.Equal("Draft", fixture.Engine.GetConfig().Profiles[0].Name);
        Assert.False(File.Exists(fixture.Storage.PrimaryPath));

        rules[0] = new("other.exe");
        bindings[0] = bindings[0] with { Enabled = false };
        zones[0] = zones[0] with { Enabled = false };
        applications[0] = applications[0] with { Enabled = false };
        var snapshot = Assert.Single(fixture.Manager.GetCurrent().ApplicationProfiles);
        Assert.True(snapshot.Enabled);
        Assert.True(snapshot.Zones[0].Enabled);
        Assert.True(snapshot.Zones[0].Bindings[0].Enabled);
        Assert.Equal("editor.exe", Assert.Single(snapshot.ApplicationRules).ProcessName);
        Assert.Throws<NotSupportedException>(() => ((IList<ApplicationMatchRule>)snapshot.ApplicationRules)[0] = rules[0]);
    }

    [Fact]
    public async Task InvalidDraftAndStoppedEngineKeepTheLastAppliedConfiguration()
    {
        await using var fixture = new Fixture();
        var original = fixture.Manager.GetCurrent();
        var invalid = original with { Global = original.Global with { Feedback = new() { Width = 1 } } };
        var changes = 0;
        fixture.Manager.ConfigurationChanged += (_, _) => changes++;

        Assert.Equal("$.global.feedback.width", Assert.Single(fixture.Manager.Validate(invalid)).Path);
        var rejected = fixture.Manager.Apply(invalid);
        Assert.Equal(ConfigurationStatus.InvalidConfiguration, rejected.Status);
        Assert.Equal("$.global.feedback.width", Assert.Single(rejected.Diagnostics).JsonPath);
        Assert.Equal("$", Assert.Single(fixture.Manager.Apply(null).Diagnostics).JsonPath);
        var unsupported = fixture.Manager.Apply(original with { SchemaVersion = 3 });
        Assert.Equal(ConfigurationStatus.UnsupportedSchemaVersion, unsupported.Status);
        Assert.Equal("$.schemaVersion", Assert.Single(unsupported.Diagnostics).JsonPath);

        fixture.Engine.Shutdown();
        Assert.Equal(ConfigurationStatus.Conflict, fixture.Manager.Apply(Named("Stopped")).Status);
        Assert.Same(original, fixture.Manager.GetCurrent());
        Assert.Equal(0, changes);
    }

    [Fact]
    public async Task SaveReloadAndRestoreDefaultsAreSeparateOperations()
    {
        await using var fixture = new Fixture();
        var changes = new List<string>();
        fixture.Manager.ConfigurationChanged += (_, config) => changes.Add(config.DefaultProfile.DisplayName);

        fixture.Manager.Apply(Named("Saved"));
        Assert.Equal(ConfigurationStatus.Success, (await fixture.Manager.SaveAsync()).Status);
        Assert.Equal(ConfigurationStatus.Success, fixture.Manager.RestoreDefaults().Status);
        Assert.Equal(PadXConfiguration.CreateDefault().DefaultProfile.DisplayName,
            fixture.Manager.GetCurrent().DefaultProfile.DisplayName);
        var reloaded = await fixture.Manager.ReloadAsync();
        Assert.Equal(ConfigurationStatus.Success, reloaded.Status);
        Assert.Same(reloaded.Configuration, fixture.Manager.GetCurrent());
        Assert.Equal(["Saved", PadXConfiguration.CreateDefault().DefaultProfile.DisplayName, "Saved"], changes);
    }

    [Fact]
    public async Task ImportAndExportRoundTripAllSettingsWithoutApplyingOrSaving()
    {
        await using var fixture = new Fixture();
        var defaults = Named("Shared");
        var zone = defaults.DefaultProfile.Zones[0] with
        {
            Enabled = false,
            Geometry = new("custom", 0.2, 0.1, 0.3, 0.8),
            Sensitivity = new(Brightness: 600),
            Bindings = [new(GestureKind.Slide, new("brightness")
            {
                Sensitivity = 725, Minimum = 10, Maximum = 75, LockCursor = false
            }) { Enabled = false, Direction = GestureDirection.Up, Feedback = new() { Enabled = false, Width = 200 } }]
        };
        var proposed = defaults with
        {
            Global = defaults.Global with
            {
                PauseInFullscreen = false, StartInPracticeMode = true, CursorLock = new(false),
                Sensitivity = new(350, 700), Feedback = new() { Theme = FeedbackTheme.Light }
            },
            ApplicationProfiles = [new("editor", "Editor", [zone])
            {
                Enabled = false, Sensitivity = new(450), ApplicationRules = [new("editor.exe")]
            }]
        };
        fixture.Manager.Apply(proposed);
        var current = fixture.Manager.GetCurrent();
        var changes = 0;
        fixture.Manager.ConfigurationChanged += (_, _) => changes++;
        var export = Path.Combine(fixture.Root, "export.json");

        Assert.Equal(ConfigurationStatus.Success, (await fixture.Manager.ExportAsync(export)).Status);
        Assert.Equal(ConfigurationStatus.IoFailure, (await fixture.Manager.ExportAsync(export)).Status);
        var imported = await fixture.Manager.ImportAsync(export);
        Assert.Equal(ConfigurationStatus.Success, imported.Status);
        Assert.Equal(JsonSerializer.Serialize(proposed, ConfigurationJson.Options),
            JsonSerializer.Serialize(imported.Configuration, ConfigurationJson.Options));
        Assert.False(File.Exists(fixture.Storage.PrimaryPath));
        Assert.Same(current, fixture.Manager.GetCurrent());
        Assert.Equal(0, changes);
    }

    [Theory]
    [InlineData("{ broken", ConfigurationStatus.InvalidJson, "$")]
    [InlineData("{\"schemaVersion\":6}", ConfigurationStatus.UnsupportedSchemaVersion, "$.schemaVersion")]
    [InlineData("{\"version\":1}", ConfigurationStatus.UnsupportedSchemaVersion, "$.version")]
    public async Task InvalidImportsReturnDiagnosticsWithoutChangingRuntime(string json, ConfigurationStatus status,
        string jsonPath)
    {
        await using var fixture = new Fixture();
        var original = fixture.Manager.GetCurrent();
        var path = Path.Combine(fixture.Root, "invalid.json");
        await File.WriteAllTextAsync(path, json);

        var result = await fixture.Manager.ImportAsync(path);
        Assert.Equal(status, result.Status);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(path, diagnostic.FilePath);
        Assert.Equal(jsonPath, diagnostic.JsonPath);
        Assert.Same(original, fixture.Manager.GetCurrent());
    }

    [Fact]
    public async Task ImportReportsFieldErrorsForWellFormedButInvalidDocuments()
    {
        await using var fixture = new Fixture();
        var current = fixture.Manager.GetCurrent();
        var invalid = current with { Global = current.Global with { Sensitivity = new(Volume: -10) } };
        var path = Path.Combine(fixture.Root, "invalid-settings.json");
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(invalid, ConfigurationJson.Options));

        var imported = await fixture.Manager.ImportAsync(path);
        Assert.Equal(ConfigurationStatus.InvalidConfiguration, imported.Status);
        Assert.Equal("$.global.sensitivity.volume", Assert.Single(imported.Diagnostics).JsonPath);
        Assert.Same(current, fixture.Manager.GetCurrent());
    }

    [Fact]
    public async Task FailedSaveAndReloadKeepRuntimeAndDoNotReplaceInvalidFiles()
    {
        await using var fixture = new Fixture();
        fixture.Manager.Apply(Named("Unsaved"));
        var current = fixture.Manager.GetCurrent();
        var changes = 0;
        fixture.Manager.ConfigurationChanged += (_, _) => changes++;
        const string damaged = "{ broken";
        await File.WriteAllTextAsync(fixture.Storage.PrimaryPath, damaged);

        Assert.Equal(ConfigurationStatus.RecoveryRequired, (await fixture.Manager.SaveAsync()).Status);
        Assert.Equal(ConfigurationStatus.RecoveryRequired, (await fixture.Manager.ReloadAsync()).Status);
        Assert.Equal(damaged, await File.ReadAllTextAsync(fixture.Storage.PrimaryPath));
        Assert.Same(current, fixture.Manager.GetCurrent());
        Assert.Equal(0, changes);
    }

    [Fact]
    public async Task StorageAccessFailureLeavesTheCurrentSnapshotActive()
    {
        await using var fixture = new Fixture();
        var current = fixture.Manager.GetCurrent();
        fixture.Storage.BeforeRead = () => throw new UnauthorizedAccessException("Store access denied.");

        var saved = await fixture.Manager.SaveAsync();
        var reloaded = await fixture.Manager.ReloadAsync();
        Assert.Equal(ConfigurationStatus.AccessDenied, saved.Status);
        Assert.Equal(ConfigurationStatus.AccessDenied, reloaded.Status);
        Assert.Equal(fixture.Storage.PrimaryPath, Assert.Single(reloaded.Diagnostics).FilePath);
        Assert.Same(current, fixture.Manager.GetCurrent());
    }

    [Fact]
    public async Task RecoveredBackupIsAppliedAndRetainsRecoveryDiagnostics()
    {
        await using var fixture = new Fixture();
        fixture.Manager.Apply(Named("Backup"));
        Assert.Equal(ConfigurationStatus.Success, (await fixture.Manager.SaveAsync()).Status);
        fixture.Manager.Apply(Named("Primary"));
        Assert.Equal(ConfigurationStatus.Success, (await fixture.Manager.SaveAsync()).Status);
        await File.WriteAllTextAsync(fixture.Storage.PrimaryPath, "{ broken");
        PadXConfiguration? notified = null;
        fixture.Manager.ConfigurationChanged += (_, config) => notified = config;

        var result = await fixture.Manager.ReloadAsync();
        Assert.Equal(ConfigurationStatus.Recovered, result.Status);
        Assert.Equal("Backup", fixture.Manager.GetCurrent().DefaultProfile.DisplayName);
        Assert.Same(fixture.Manager.GetCurrent(), notified);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.FilePath == fixture.Storage.BackupPath);
        Assert.Single(Directory.GetFiles(fixture.Root, "*.invalid-primary-*.json"));
    }

    [Fact]
    public async Task SubscribersCanUnsubscribeAndOneFailureDoesNotPreventOtherNotifications()
    {
        await using var fixture = new Fixture();
        var firstCalls = 0;
        var remaining = new List<PadXConfiguration>();
        void First(object? sender, PadXConfiguration configuration)
        {
            firstCalls++;
            fixture.Manager.ConfigurationChanged -= First;
            throw new InvalidOperationException("Subscriber failed.");
        }

        fixture.Manager.ConfigurationChanged += First;
        fixture.Manager.ConfigurationChanged += (_, config) => remaining.Add(config);
        var first = fixture.Manager.Apply(Named("First"));
        var second = fixture.Manager.Apply(Named("Second"));

        Assert.Equal(1, firstCalls);
        Assert.Collection(remaining, config => Assert.Same(first.Configuration, config),
            config => Assert.Same(second.Configuration, config));
    }

    [Fact]
    public async Task ReloadDoesNotBlockReadsOrApplyAndConflictsWithNewerEdits()
    {
        await using var fixture = new Fixture();
        fixture.Manager.Apply(Named("Stored"));
        Assert.Equal(ConfigurationStatus.Success, (await fixture.Manager.SaveAsync()).Status);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Storage.BeforeRead = async () =>
        {
            entered.TrySetResult();
            await resume.Task.WaitAsync(Timeout);
        };
        var changes = new List<string>();
        fixture.Manager.ConfigurationChanged += (_, config) => changes.Add(config.DefaultProfile.DisplayName);
        var reloading = fixture.Manager.ReloadAsync();
        await entered.Task.WaitAsync(Timeout);
        try
        {
            Assert.Equal("Stored", (await Task.Run(fixture.Manager.GetCurrent).WaitAsync(Timeout)).DefaultProfile.DisplayName);
            var applied = await Task.Run(() => fixture.Manager.Apply(Named("New edit"))).WaitAsync(Timeout);
            Assert.Equal(ConfigurationStatus.Success, applied.Status);
        }
        finally { resume.TrySetResult(); }
        Assert.Equal(ConfigurationStatus.Conflict, (await reloading.WaitAsync(Timeout)).Status);
        Assert.Equal(["New edit"], changes);
        Assert.Equal("New edit", fixture.Manager.GetCurrent().DefaultProfile.DisplayName);
    }

    [Fact]
    public async Task ConcurrentAppliesAndReadsOnlyExposeCompleteSnapshots()
    {
        await using var fixture = new Fixture();
        fixture.Manager.Apply(Named("Initial"));
        await Parallel.ForAsync(0, 200, (index, _) =>
        {
            if (index % 2 == 0)
                Assert.Equal(ConfigurationStatus.Success, fixture.Manager.Apply(Named(index.ToString())).Status);
            else
            {
                var snapshot = fixture.Manager.GetCurrent();
                Assert.Equal(snapshot.DefaultProfile.DisplayName, snapshot.DefaultProfile.Zones[0].DisplayName);
            }
            return ValueTask.CompletedTask;
        });
    }

    private static PadXConfiguration Named(string name)
    {
        var defaults = PadXConfiguration.CreateDefault();
        return defaults with
        {
            DefaultProfile = defaults.DefaultProfile with
            {
                DisplayName = name,
                Zones = [defaults.DefaultProfile.Zones[0] with { DisplayName = name }, defaults.DefaultProfile.Zones[1]]
            }
        };
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("padx-manager-");
        private readonly SlideActionRunner runner = new(_ => throw new InvalidOperationException(), _ => { });
        public string Root => directory.FullName;
        public StorageWithReadHook Storage { get; }
        public PadXEngine Engine { get; }
        public IPadXConfigurationManager Manager { get; }

        public Fixture()
        {
            Storage = new(new FileConfigurationStorage(Root));
            Engine = new(PadXConfiguration.CreateDefault(), runner);
            Manager = new PadXConfigurationManager(new ConfigurationService(Storage), Engine);
        }

        public async ValueTask DisposeAsync()
        {
            Engine.Shutdown();
            await runner.DisposeAsync();
            directory.Delete(recursive: true);
        }
    }

    private sealed class StorageWithReadHook(FileConfigurationStorage storage) : IConfigurationStorage
    {
        public Func<Task>? BeforeRead { get; set; }
        public string PrimaryPath => storage.PrimaryPath;
        public string BackupPath => storage.BackupPath;

        public ValueTask<IDisposable> AcquireAsync(CancellationToken cancellationToken) =>
            storage.AcquireAsync(cancellationToken);

        public async Task<byte[]> ReadAsync(string path, CancellationToken cancellationToken)
        {
            if (BeforeRead is { } beforeRead)
                await beforeRead();
            return await storage.ReadAsync(path, cancellationToken);
        }

        public Task WriteAtomicallyAsync(string path, ReadOnlyMemory<byte> content, bool overwrite,
            CancellationToken cancellationToken) => storage.WriteAtomicallyAsync(path, content, overwrite, cancellationToken);
    }
}
