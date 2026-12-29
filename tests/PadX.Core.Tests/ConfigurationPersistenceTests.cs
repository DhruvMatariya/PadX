using System.Text;
using System.Text.Json;
using PadX.Core.Configuration;
using Xunit;

namespace PadX.Core.Tests;

public sealed class ConfigurationPersistenceTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task FreshStoreReportsMissingUntilDefaultsAreExplicitlyInitialized()
    {
        using var store = new TestStore();
        var service = store.Service;
        Assert.False(Directory.Exists(store.DirectoryPath));
        Assert.Empty(service.Validate(service.CreateDefault()));
        Assert.Equal(ConfigurationStatus.NotFound, (await service.LoadAsync()).Status);
        Assert.False(File.Exists(store.Storage.PrimaryPath));

        var created = await service.InitializeDefaultAsync();
        Assert.Equal(ConfigurationStatus.Success, created.Status);
        Assert.Equal(PadXConfiguration.CurrentSchemaVersion, created.Configuration!.SchemaVersion);
        Assert.True(File.Exists(store.Storage.PrimaryPath));
        Assert.False(File.Exists(store.Storage.BackupPath));
        Assert.Equal(ConfigurationStatus.Conflict, (await service.InitializeDefaultAsync()).Status);
    }

    [Fact]
    public async Task SaveRoundTripsAndBacksUpTheExactPreviousValidFile()
    {
        using var store = new TestStore();
        var first = NamedConfiguration("First");
        Assert.Equal(ConfigurationStatus.Success, (await store.Service.SaveAsync(first)).Status);
        var previous = await File.ReadAllTextAsync(store.Storage.PrimaryPath);
        Assert.False(File.Exists(store.Storage.BackupPath));

        var second = NamedConfiguration("Second");
        Assert.Equal(ConfigurationStatus.Success, (await store.Service.SaveAsync(second)).Status);
        var afterRestart = new ConfigurationService(new FileConfigurationStorage(store.DirectoryPath));

        var loaded = await afterRestart.LoadAsync();
        Assert.Equal(ConfigurationStatus.Success, loaded.Status);
        Assert.Equal(JsonSerializer.Serialize(second, ConfigurationJson.Options),
            JsonSerializer.Serialize(loaded.Configuration, ConfigurationJson.Options));
        Assert.Equal(previous, await File.ReadAllTextAsync(store.Storage.BackupPath));
    }

    [Fact]
    public async Task InvalidSaveAndExportLeaveFilesUntouched()
    {
        using var store = new TestStore();
        await store.Service.SaveAsync(NamedConfiguration("First"));
        await store.Service.SaveAsync(NamedConfiguration("Second"));
        var primary = await File.ReadAllTextAsync(store.Storage.PrimaryPath);
        var backup = await File.ReadAllTextAsync(store.Storage.BackupPath);
        var invalid = NamedConfiguration(" ");

        var save = await store.Service.SaveAsync(invalid);
        var exportPath = Path.Combine(store.Root, "invalid.json");
        var export = await store.Service.ExportAsync(invalid, exportPath);

        Assert.Equal(ConfigurationStatus.InvalidConfiguration, save.Status);
        Assert.Equal(ConfigurationStatus.InvalidConfiguration, export.Status);
        Assert.Equal("$.defaultProfile.displayName", Assert.Single(save.Diagnostics).JsonPath);
        Assert.Equal(primary, await File.ReadAllTextAsync(store.Storage.PrimaryPath));
        Assert.Equal(backup, await File.ReadAllTextAsync(store.Storage.BackupPath));
        Assert.False(File.Exists(exportPath));
    }

    [Fact]
    public async Task FailedCommitPreservesThePrimaryAndThePreviousGoodVersion()
    {
        using var store = new TestStore();
        await store.Service.SaveAsync(NamedConfiguration("Original"));
        var original = await File.ReadAllTextAsync(store.Storage.PrimaryPath);
        var failing = new ConfigurationService(new WriteHook(store.Storage, (path, _) =>
        {
            if (path == store.Storage.PrimaryPath)
                throw new IOException("Simulated disk full at commit.");
            return Task.CompletedTask;
        }));

        var result = await failing.SaveAsync(NamedConfiguration("Replacement"));

        Assert.Equal(ConfigurationStatus.IoFailure, result.Status);
        Assert.Contains("disk full", Assert.Single(result.Diagnostics).Message);
        Assert.Equal(original, await File.ReadAllTextAsync(store.Storage.PrimaryPath));
        Assert.Equal(original, await File.ReadAllTextAsync(store.Storage.BackupPath));
    }

    [Fact]
    public async Task RealRenameFailureRemovesTheStagedFileAndLeavesThePrimaryUntouched()
    {
        using var store = new TestStore();
        await store.Service.SaveAsync(NamedConfiguration("Original"));
        var original = await File.ReadAllTextAsync(store.Storage.PrimaryPath);
        Directory.CreateDirectory(store.Storage.BackupPath);

        var result = await store.Service.SaveAsync(NamedConfiguration("Replacement"));

        // Replacing a directory with a file can report access denied or an I/O error, depending on the OS.
        Assert.Contains(result.Status, new[] { ConfigurationStatus.IoFailure, ConfigurationStatus.AccessDenied });
        Assert.Equal(store.Storage.BackupPath, Assert.Single(result.Diagnostics).FilePath);
        Assert.Equal(original, await File.ReadAllTextAsync(store.Storage.PrimaryPath));
        Assert.True(Directory.Exists(store.Storage.BackupPath));
        Assert.Empty(Directory.GetFiles(store.DirectoryPath, "*.tmp"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MissingOrMalformedPrimaryRecoversOnlyFromAValidatedBackup(bool primaryMissing)
    {
        using var store = new TestStore();
        await store.Service.SaveAsync(NamedConfiguration("Backup"));
        await store.Service.SaveAsync(NamedConfiguration("Primary"));
        var backup = await File.ReadAllTextAsync(store.Storage.BackupPath);
        if (primaryMissing)
            File.Delete(store.Storage.PrimaryPath);
        else
            await File.WriteAllTextAsync(store.Storage.PrimaryPath, "{ damaged");

        var recovered = await store.Service.LoadAsync();

        Assert.Equal(ConfigurationStatus.Recovered, recovered.Status);
        Assert.Equal("Backup", recovered.Configuration!.DefaultProfile.DisplayName);
        Assert.Equal(backup, await File.ReadAllTextAsync(store.Storage.PrimaryPath));
        Assert.Equal(backup, await File.ReadAllTextAsync(store.Storage.BackupPath));
        Assert.Contains(recovered.Diagnostics, diagnostic => diagnostic.Message.Contains("Restored"));
        if (!primaryMissing)
        {
            var archive = Assert.Single(Directory.GetFiles(store.DirectoryPath, "*.invalid-primary-*.json"));
            Assert.Equal("{ damaged", await File.ReadAllTextAsync(archive));
        }
    }

    [Fact]
    public async Task UnusableFilesArePreservedUntilExplicitDefaultInitialization()
    {
        using var store = new TestStore();
        Directory.CreateDirectory(store.DirectoryPath);
        await File.WriteAllTextAsync(store.Storage.PrimaryPath, "{ bad primary");
        const string invalidBackup = """{"schemaVersion":2,"global":{},"defaultProfile":null,"applicationProfiles":[]}""";
        await File.WriteAllTextAsync(store.Storage.BackupPath, invalidBackup);

        var loaded = await store.Service.LoadAsync();
        Assert.Equal(ConfigurationStatus.RecoveryRequired, loaded.Status);
        Assert.Contains(loaded.Diagnostics, error => error.FilePath == store.Storage.BackupPath &&
            error.JsonPath == "$.defaultProfile");
        Assert.Equal(ConfigurationStatus.RecoveryRequired, (await store.Service.SaveAsync(NamedConfiguration("New"))).Status);
        Assert.Equal("{ bad primary", await File.ReadAllTextAsync(store.Storage.PrimaryPath));
        Assert.Equal(invalidBackup, await File.ReadAllTextAsync(store.Storage.BackupPath));
        Assert.Empty(Directory.GetFiles(store.DirectoryPath, "*.invalid-*.json"));

        var initialized = await store.Service.InitializeDefaultAsync();
        Assert.Equal(ConfigurationStatus.Success, initialized.Status);
        Assert.Equal("Global", (await store.Service.LoadAsync()).Configuration!.DefaultProfile.DisplayName);
        await store.Service.SaveAsync(NamedConfiguration("After recovery"));
        Assert.Equal("{ bad primary", await File.ReadAllTextAsync(
            Assert.Single(Directory.GetFiles(store.DirectoryPath, "*.invalid-primary-*.json"))));
        Assert.Equal(invalidBackup, await File.ReadAllTextAsync(
            Assert.Single(Directory.GetFiles(store.DirectoryPath, "*.invalid-backup-*.json"))));
    }

    [Fact]
    public async Task AValidBackupCannotBeReplacedWithDefaults()
    {
        using var store = new TestStore();
        await store.Service.SaveAsync(NamedConfiguration("Backup"));
        await store.Service.SaveAsync(NamedConfiguration("Primary"));
        await File.WriteAllTextAsync(store.Storage.PrimaryPath, "{ damaged");
        var backup = await File.ReadAllTextAsync(store.Storage.BackupPath);

        Assert.Equal(ConfigurationStatus.Conflict, (await store.Service.InitializeDefaultAsync()).Status);
        Assert.Equal(ConfigurationStatus.RecoveryRequired, (await store.Service.SaveAsync(NamedConfiguration("Attempt"))).Status);
        Assert.Equal(backup, await File.ReadAllTextAsync(store.Storage.BackupPath));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(42)]
    public async Task ANewerSchemaIsNeverDowngradedViaBackupOrSave(int version)
    {
        using var store = new TestStore();
        await store.Service.SaveAsync(NamedConfiguration("Backup"));
        await store.Service.SaveAsync(NamedConfiguration("Primary"));
        var foreign = $$"""{"schemaVersion":{{version}},"newField":true}""";
        await File.WriteAllTextAsync(store.Storage.PrimaryPath, foreign);

        var result = await store.Service.LoadAsync();
        Assert.Equal(ConfigurationStatus.UnsupportedSchemaVersion, result.Status);
        Assert.Equal("$.schemaVersion", Assert.Single(result.Diagnostics).JsonPath);
        Assert.Equal(ConfigurationStatus.UnsupportedSchemaVersion,
            (await store.Service.SaveAsync(NamedConfiguration("Replacement"))).Status);
        Assert.Equal(ConfigurationStatus.UnsupportedSchemaVersion, (await store.Service.InitializeDefaultAsync()).Status);
        Assert.Equal(foreign, await File.ReadAllTextAsync(store.Storage.PrimaryPath));
    }

    [Fact]
    public async Task ImportValidatesWithoutChangingTheActiveStoreAndAcceptsUtf8Bom()
    {
        using var store = new TestStore();
        await store.Service.SaveAsync(NamedConfiguration("Active"));
        var saved = await File.ReadAllTextAsync(store.Storage.PrimaryPath);
        var incoming = Path.Combine(store.Root, "incoming.json");
        var json = JsonSerializer.Serialize(NamedConfiguration("Imported"), ConfigurationJson.Options);
        await File.WriteAllTextAsync(incoming, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        var imported = await store.Service.ImportAsync(incoming);
        Assert.Equal(ConfigurationStatus.Success, imported.Status);
        Assert.Equal("Imported", imported.Configuration!.DefaultProfile.DisplayName);

        await File.WriteAllTextAsync(incoming, """{"schemaVersion":2,"schemaVersion":2}""");
        Assert.Equal(ConfigurationStatus.InvalidJson, (await store.Service.ImportAsync(incoming)).Status);
        await File.WriteAllTextAsync(incoming, """{"schemaVersion":90}""");
        Assert.Equal(ConfigurationStatus.UnsupportedSchemaVersion, (await store.Service.ImportAsync(incoming)).Status);
        await File.WriteAllTextAsync(incoming, """{"schemaVersion":2,"global":{},"defaultProfile":null,"applicationProfiles":[]}""");
        Assert.Equal(ConfigurationStatus.InvalidConfiguration, (await store.Service.ImportAsync(incoming)).Status);
        Assert.Equal(saved, await File.ReadAllTextAsync(store.Storage.PrimaryPath));
        Assert.False(File.Exists(store.Storage.BackupPath));
    }

    [Fact]
    public async Task ExportWritesPortableV2ToANewFileAndPreservesExistingDestinations()
    {
        using var store = new TestStore();
        var path = Path.Combine(store.Root, "exports", "portable.json");
        Assert.Equal(ConfigurationStatus.Success, (await store.Service.ExportAsync(NamedConfiguration("Export"), path)).Status);
        var exported = await File.ReadAllTextAsync(path);
        using var json = JsonDocument.Parse(exported);
        Assert.Equal(2, json.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.DoesNotContain(store.Root, exported);
        Assert.False(Directory.Exists(store.DirectoryPath));

        Assert.Equal(ConfigurationStatus.IoFailure, (await store.Service.ExportAsync(NamedConfiguration("Overwrite"), path)).Status);
        Assert.Equal(exported, await File.ReadAllTextAsync(path));
        Assert.Equal(ConfigurationStatus.Conflict,
            (await store.Service.ExportAsync(NamedConfiguration("Active"), store.Storage.PrimaryPath)).Status);
    }

    [Fact]
    public async Task LegacyReaderFormatStillRoundTripsAndCannotBeImportedAsV2()
    {
        using var store = new TestStore();
        const string legacy = """
            {"version":1,"pauseInFullscreen":true,"zones":[{"id":"left","x":0,"y":0,"w":0.15,"h":1}],
             "profiles":[{"name":"Global","process":null,"bindings":[{"zone":"left","gesture":"slide",
             "actions":[{"type":"brightness","sensitivity":400}]}]}]}
            """;
        var path = Path.Combine(store.Root, "legacy.json");
        await File.WriteAllTextAsync(path, legacy);
        var currentReader = JsonSerializer.Deserialize<AppConfig>(legacy, JsonSerializerOptions.Web);
        Assert.NotNull(currentReader);
        Assert.Equal(1, currentReader.Version);
        Assert.Equal(400, currentReader.Profiles[0].Bindings[0].Actions[0].Sensitivity);

        var result = await store.Service.ImportAsync(path);
        Assert.Equal(ConfigurationStatus.UnsupportedSchemaVersion, result.Status);
        Assert.Equal("$.version", Assert.Single(result.Diagnostics).JsonPath);
        Assert.Equal(legacy, await File.ReadAllTextAsync(path));
        Assert.False(Directory.Exists(store.DirectoryPath));
    }

    [Fact]
    public async Task ConcurrentSavesThroughIndependentStoresKeepTwoCompleteVersions()
    {
        using var store = new TestStore();
        await store.Service.SaveAsync(NamedConfiguration("Before"));
        var begin = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var names = Enumerable.Range(0, 12).Select(index => $"Concurrent-{index}").ToArray();
        var writes = names.Select(async name =>
        {
            var service = new ConfigurationService(new FileConfigurationStorage(store.DirectoryPath));
            await begin.Task;
            return await service.SaveAsync(NamedConfiguration(name));
        }).ToArray();

        begin.SetResult();
        Assert.All(await Task.WhenAll(writes).WaitAsync(TestTimeout),
            item => Assert.True(item.Status == ConfigurationStatus.Success, string.Join(", ", item.Diagnostics)));
        var primary = (await store.Service.LoadAsync()).Configuration!.DefaultProfile.DisplayName;
        var backup = (await store.Service.ImportAsync(store.Storage.BackupPath)).Configuration!.DefaultProfile.DisplayName;
        Assert.Contains(primary, names);
        Assert.Contains(backup, names);
        Assert.NotEqual(primary, backup);
        Assert.Empty(Directory.GetFiles(store.DirectoryPath, "*.tmp"));
    }

    [Fact]
    public async Task ACancelledSaveWaitingForAnotherWriterDoesNotTouchTheStore()
    {
        using var store = new TestStore();
        await store.Service.SaveAsync(NamedConfiguration("Before"));
        var before = await File.ReadAllTextAsync(store.Storage.PrimaryPath);
        using var lockHandle = await store.Storage.AcquireAsync(default);
        using var cancellation = new CancellationTokenSource();
        var secondService = new ConfigurationService(new FileConfigurationStorage(store.DirectoryPath));
        var pending = secondService.SaveAsync(NamedConfiguration("Cancelled"), cancellation.Token);
        Assert.False(pending.IsCompleted);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(before, await File.ReadAllTextAsync(store.Storage.PrimaryPath));
        Assert.False(File.Exists(store.Storage.BackupPath));
    }

    [Fact]
    public async Task CancellationBeforeFinalCommitPreservesThePrimary()
    {
        using var store = new TestStore();
        await store.Service.SaveAsync(NamedConfiguration("Before"));
        var before = await File.ReadAllTextAsync(store.Storage.PrimaryPath);
        using var cancellation = new CancellationTokenSource();
        var enteredCommit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new ConfigurationService(new WriteHook(store.Storage, (path, token) =>
        {
            if (path != store.Storage.PrimaryPath)
                return Task.CompletedTask;
            enteredCommit.SetResult();
            return Task.Delay(Timeout.InfiniteTimeSpan, token);
        }));

        var save = service.SaveAsync(NamedConfiguration("Cancelled"), cancellation.Token);
        try { await enteredCommit.Task.WaitAsync(TestTimeout); }
        finally { cancellation.Cancel(); }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => save);
        Assert.Equal(before, await File.ReadAllTextAsync(store.Storage.PrimaryPath));
        Assert.Equal(before, await File.ReadAllTextAsync(store.Storage.BackupPath));
        Assert.Empty(Directory.GetFiles(store.DirectoryPath, "*.tmp"));
    }

    [Fact]
    public async Task StoreRemovesOnlyItsRecognizedAbandonedTemporaryFiles()
    {
        using var store = new TestStore();
        Directory.CreateDirectory(store.DirectoryPath);
        var abandoned = Path.Combine(store.DirectoryPath, $".padx-configuration-v2-{Guid.NewGuid():N}.tmp");
        var unrelated = Path.Combine(store.DirectoryPath, ".padx-configuration-v2-not-owned.tmp");
        await File.WriteAllTextAsync(abandoned, "interrupted transaction");
        await File.WriteAllTextAsync(unrelated, "keep");

        Assert.Equal(ConfigurationStatus.NotFound, (await store.Service.LoadAsync()).Status);
        Assert.False(File.Exists(abandoned));
        Assert.Equal("keep", await File.ReadAllTextAsync(unrelated));
    }

    [Fact]
    public async Task PermissionFailureIsReportedWithoutChangingTheFile()
    {
        using var store = new TestStore();
        await store.Service.SaveAsync(NamedConfiguration("Before"));
        var before = await File.ReadAllTextAsync(store.Storage.PrimaryPath);
        var denied = new ConfigurationService(new WriteHook(store.Storage, (_, _) =>
            throw new UnauthorizedAccessException("Simulated denied file access.")));

        var result = await denied.SaveAsync(NamedConfiguration("After"));

        Assert.Equal(ConfigurationStatus.AccessDenied, result.Status);
        Assert.Equal(before, await File.ReadAllTextAsync(store.Storage.PrimaryPath));
    }

    [Fact]
    public async Task DesktopFirstLaunchCreatesOnlyOneValidDefaultAcrossCompetingStarts()
    {
        using var store = new TestStore();
        var launches = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ =>
            new ConfigurationService(store.Storage, createOnMissing: true).LoadAsync()));
        foreach (var launch in launches)
        {
            Assert.Equal(ConfigurationStatus.Success, launch.Status);
            Assert.Equal(ConfigurationRevision.Compute(PadXConfiguration.CreateDefault()),
                ConfigurationRevision.Compute(launch.Configuration!));
        }
        Assert.False(File.Exists(store.Storage.BackupPath));
        Assert.Equal(ConfigurationStatus.Success, (await store.Service.LoadAsync()).Status);
    }

    [Fact]
    public async Task SeparateUserRootsRetainIndependentSettingsAfterRestart()
    {
        using var first = new TestStore();
        using var second = new TestStore();
        await first.Service.SaveAsync(NamedConfiguration("Work"));
        var before = await File.ReadAllBytesAsync(first.Storage.PrimaryPath);
        var other = await new ConfigurationService(second.Storage, true).LoadAsync();
        Assert.False(other.Configuration!.Global.StartInPracticeMode);
        var original = await new ConfigurationService(first.Storage, true).LoadAsync();
        Assert.Equal("Work", original.Configuration!.DefaultProfile.DisplayName);
        Assert.Equal(before, await File.ReadAllBytesAsync(first.Storage.PrimaryPath));
    }

    [Fact]
    public async Task OlderV2UsesDefaultsWithoutRewritingTheFile()
    {
        using var store = new TestStore();
        Directory.CreateDirectory(store.DirectoryPath);
        var json = JsonSerializer.SerializeToNode(PadXConfiguration.CreateDefault(), ConfigurationJson.Options)!;
        json["global"] = new System.Text.Json.Nodes.JsonObject();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(json);
        await File.WriteAllBytesAsync(store.Storage.PrimaryPath, bytes);
        var loaded = await new ConfigurationService(store.Storage, true).LoadAsync();
        Assert.False(loaded.Configuration!.Global.StartWithWindows);
        Assert.True(loaded.Configuration.Global.PauseInFullscreen);
        Assert.True(loaded.Configuration.Global.CursorLock.Enabled);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(store.Storage.PrimaryPath));
    }

    [Theory]
    [InlineData("broken", ConfigurationStatus.RecoveryRequired)]
    [InlineData("""{"schemaVersion":900}""", ConfigurationStatus.UnsupportedSchemaVersion)]
    [InlineData("""{"version":1}""", ConfigurationStatus.UnsupportedSchemaVersion)]
    public async Task DesktopDoesNotInitializeOverExistingEvidence(string contents, ConfigurationStatus status)
    {
        using var store = new TestStore();
        Directory.CreateDirectory(store.DirectoryPath);
        await File.WriteAllTextAsync(store.Storage.PrimaryPath, contents);
        await File.WriteAllTextAsync(store.Storage.BackupPath, "damaged");
        Assert.Equal(status, (await new ConfigurationService(store.Storage, true).LoadAsync()).Status);
        Assert.Equal(contents, await File.ReadAllTextAsync(store.Storage.PrimaryPath));
        Assert.Equal("damaged", await File.ReadAllTextAsync(store.Storage.BackupPath));
    }

    [Fact]
    public async Task FutureBackupPreventsRotationEvenWithValidPrimary()
    {
        using var store = new TestStore();
        await store.Service.SaveAsync(NamedConfiguration("Before"));
        const string future = """{"schemaVersion":99}""";
        await File.WriteAllTextAsync(store.Storage.BackupPath, future);
        Assert.Equal(ConfigurationStatus.UnsupportedSchemaVersion,
            (await store.Service.SaveAsync(NamedConfiguration("After"))).Status);
        Assert.Equal(future, await File.ReadAllTextAsync(store.Storage.BackupPath));
        Assert.Equal("Before", (await store.Service.LoadAsync()).Configuration!.DefaultProfile.DisplayName);
    }

    [Fact]
    public async Task InterruptedRotationPreservesDamagedBackupAndLastValidSettings()
    {
        using var store = new TestStore();
        await store.Service.SaveAsync(NamedConfiguration("Before"));
        await File.WriteAllTextAsync(store.Storage.BackupPath, "damaged");
        var interrupted = new ConfigurationService(new WriteHook(store.Storage, (path, _) =>
            path == store.Storage.PrimaryPath ? throw new IOException("Interrupted") : Task.CompletedTask));
        Assert.Equal(ConfigurationStatus.IoFailure, (await interrupted.SaveAsync(NamedConfiguration("After"))).Status);
        var archive = Assert.Single(Directory.GetFiles(store.DirectoryPath, "*.invalid-backup-*.json"));
        Assert.Equal("damaged", await File.ReadAllTextAsync(archive));
        File.Delete(store.Storage.PrimaryPath);
        var recovered = await new ConfigurationService(store.Storage, true).LoadAsync();
        Assert.Equal(ConfigurationStatus.Recovered, recovered.Status);
        Assert.Equal("Before", recovered.Configuration!.DefaultProfile.DisplayName);
    }

    [Fact]
    public async Task DeniedFirstWriteLeavesNoPartialSettings()
    {
        using var store = new TestStore();
        var denied = new ConfigurationService(new WriteHook(store.Storage, (_, _) =>
            throw new UnauthorizedAccessException()), true);
        var result = await denied.LoadAsync();
        Assert.Equal(ConfigurationStatus.AccessDenied, result.Status);
        Assert.Contains("permissions", Assert.Single(result.Diagnostics).Message);
        Assert.False(File.Exists(store.Storage.PrimaryPath));
    }

    private static PadXConfiguration NamedConfiguration(string name)
    {
        var defaults = PadXConfiguration.CreateDefault();
        return defaults with
        {
            DefaultProfile = defaults.DefaultProfile with { DisplayName = name },
            Global = defaults.Global with { StartInPracticeMode = true }
        };
    }

    private sealed class TestStore : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("padx-config-test-").FullName;
        public string DirectoryPath { get; }
        public FileConfigurationStorage Storage { get; }
        public ConfigurationService Service { get; }

        public TestStore()
        {
            DirectoryPath = Path.Combine(Root, "configuration");
            Storage = new(DirectoryPath);
            Service = new(Storage);
        }

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    private sealed class WriteHook(IConfigurationStorage storage, Func<string, CancellationToken, Task> beforeWrite)
        : IConfigurationStorage
    {
        public string PrimaryPath => storage.PrimaryPath;
        public string BackupPath => storage.BackupPath;
        public ValueTask<IDisposable> AcquireAsync(CancellationToken cancellationToken) => storage.AcquireAsync(cancellationToken);
        public Task<byte[]> ReadAsync(string path, CancellationToken cancellationToken) => storage.ReadAsync(path, cancellationToken);

        public async Task WriteAtomicallyAsync(string path, ReadOnlyMemory<byte> content, bool overwrite,
            CancellationToken cancellationToken)
        {
            await beforeWrite(path, cancellationToken);
            await storage.WriteAtomicallyAsync(path, content, overwrite, cancellationToken);
        }
    }
}
