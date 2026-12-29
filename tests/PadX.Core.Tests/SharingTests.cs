using System.Text.Json;
using System.Text.Json.Nodes;
using PadX.Core.Configuration;
using Xunit;

namespace PadX.Core.Tests;

public sealed class SharingTests : IAsyncDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("padx-share-");
    private readonly SlideActionRunner runner = new(_ => throw new InvalidOperationException(), _ => { });
    private readonly PadXConfigurationManager manager;
    private readonly FileConfigurationStorage files;
    private readonly PresetStore store;
    private string Library => Path.Combine(root.FullName, "Presets");
    private string Portable => Path.Combine(root.FullName, "shared.padx");

    public SharingTests()
    {
        files = new(root.FullName);
        manager = new(new(files), new(PadXConfiguration.CreateDefault(), runner));
        store = new(Library, manager);
    }

    [Fact]
    public async Task PresetAndPortableCopyRetainEveryLayerAndDoNotChangeTheActiveStore()
    {
        var defaults = manager.GetCurrent();
        var widget = new WidgetDesign { Layout = WidgetLayout.Halo, Effect = WidgetEffect.Glow,
            Palette = WidgetPalette.Lilac, Accent = "#AABBCC", Anchor = new(.25, .8), Rotated = true };
        var zone = new ZoneConfiguration(new("top", .15, 0, .6, .15), "Custom", [
            new(GestureKind.Slide, new("volume") { LockCursor = false, Minimum = 12, Maximum = 90, Sensitivity = 341 })
                { Direction = GestureDirection.Left, Operation = LevelOperation.Decrease, Feedback = new() { VolumeWidget = widget } },
            new(GestureKind.Slide, new("clipboardHistory") { Sensitivity = 22 })
                { Direction = GestureDirection.Right, Operation = LevelOperation.Decrease },
            new(GestureKind.Tap, new("keyboardShortcut") { Shortcut = new("S", "Ctrl+Shift") }),
            new(GestureKind.Hold, new("none")) { Enabled = false }
        ]) { Sensitivity = new(71, 89) };
        var config = defaults with
        {
            Global = defaults.Global with { ClipboardHistoryEnabled = true, ScreenshotSoundEnabled = true,
                CursorLock = new(false), StartInPracticeMode = true, PauseInFullscreen = false,
                StartMinimized = true, DisableReaderAutoStart = true, Sensitivity = new(678, 456),
                Feedback = new() { BrightnessWidget = widget, VolumeWidget = widget, DurationMilliseconds = 950 } },
            ApplicationProfiles = [new("one", "Editor", [zone]) { Sensitivity = new(700, 800),
                ApplicationRules = [new("edit.exe"), new() { ApplicationId = "App_1234567890123!Main" }] }]
        };
        Assert.Equal(ConfigurationStatus.Success, manager.Apply(config).Status);
        var before = manager.GetCurrent();
        var preset = await store.SaveAsync("Work", "Local description");
        Assert.Equal(ConfigurationStatus.Success, (await manager.ExportAsync(Portable)).Status);
        Assert.Same(before, manager.GetCurrent());
        Assert.False(File.Exists(files.PrimaryPath));
        Assert.DoesNotContain("Local description", await File.ReadAllTextAsync(Portable));
        manager.Apply(defaults);
        var upgraded = new PadXConfigurationManager(new(files, createOnMissing: true),
            new(PadXConfiguration.CreateDefault(), runner));
        Assert.Equal(ConfigurationStatus.Success, (await upgraded.ReloadAsync()).Status);
        var reopened = new PresetStore(Library, upgraded);
        Assert.Equal(preset, Assert.Single((await reopened.ListAsync()).Items));
        var renamed = await reopened.RenameAsync(preset, "Writing");
        Assert.Equal(preset.Created, renamed.Created);
        Assert.Equal(preset.Description, renamed.Description);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.DeleteAsync(preset));
        var expected = ConfigurationRevision.Compute(config);
        Assert.Equal(expected, ConfigurationRevision.Compute((await reopened.PreviewAsync(renamed)).Configuration!));
        Assert.Equal(expected, ConfigurationRevision.Compute((await manager.ImportAsync(Portable)).Configuration!));
        await reopened.DeleteAsync(renamed);
        Assert.Empty((await store.ListAsync()).Items);
        Assert.Empty(manager.GetCurrent().ApplicationProfiles);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("../outside")]
    [InlineData(@"C:\outside")]
    [InlineData("bad\nname")]
    public async Task NamesCannotControlFilenames(string name)
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveAsync(name, ""));
        Assert.Empty((await store.ListAsync()).Items);
    }

    [Fact]
    public async Task DuplicateNamesAndDamagedFilesDoNotReplaceOtherPresets()
    {
        var a = await store.SaveAsync("Office", "");
        var b = await store.SaveAsync("Home", "");
        await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveAsync(" OFFICE ", ""));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.RenameAsync(b, "office"));
        var path = Path.Combine(Library, $"{a.Id:N}.preset");
        await File.WriteAllTextAsync(path, "{");
        var list = await store.ListAsync();
        Assert.Equal(1, list.Unreadable);
        Assert.Equal(b, Assert.Single(list.Items));
        Assert.Equal(ConfigurationStatus.Success, (await store.PreviewAsync(b)).Status);
        Assert.Equal("{", await File.ReadAllTextAsync(path));
    }

    [Theory]
    [InlineData("geometry")]
    [InlineData("duplicate")]
    [InlineData("unknown")]
    [InlineData("oversized")]
    [InlineData("length")]
    [InlineData("rules")]
    [InlineData("command")]
    [InlineData("array")]
    [InlineData("duplicateProperty")]
    [InlineData("future")]
    [InlineData("unsupportedAction")]
    [InlineData("badShortcut")]
    [InlineData("ignoredProperty")]
    [InlineData("badEnum")]
    [InlineData("malformed")]
    [InlineData("unicode")]
    public async Task UntrustedInputCannotChangeRuntimeOrSavedBytes(string attack)
    {
        var before = manager.GetCurrent();
        await manager.SaveAsync();
        var original = await File.ReadAllBytesAsync(files.PrimaryPath);
        var doc = JsonSerializer.SerializeToNode(before, ConfigurationJson.Options)!;
        var profile = doc["defaultProfile"]!;
        var zones = profile["zones"]!;
        var binding = zones[0]!["bindings"]![0]!;
        switch (attack)
        {
            case "geometry": zones[0]!["geometry"]!["w"] = -1; break;
            case "duplicate": zones[1]!["geometry"]!["id"] = "left"; break;
            case "unknown": doc["global"]!["newerSetting"] = true; break;
            case "length": profile["displayName"] = new string('a', 513); break;
            case "rules":
                doc["applicationProfiles"] = JsonNode.Parse("""[{"id":"other","displayName":"Unsafe","zones":[],"applicationRules":[{"processName":"../unsafe.exe"}]}]""");
                break;
            case "command": binding["action"]!["command"] = "run.exe"; break;
            case "array": doc["applicationProfiles"] = new JsonArray(new JsonNode?[257]); break;
            case "future": doc["schemaVersion"] = 3; break;
            case "unsupportedAction": binding["action"]!["type"] = "execute"; break;
            case "badShortcut": binding["gesture"] = "tap"; binding["action"] = JsonNode.Parse("""{"type":"keyboardShortcut","shortcut":{"key":"S","modifiers":"Alt+Alt"}}"""); break;
            case "ignoredProperty": binding["isSuppressed"] = true; break;
            case "badEnum": binding["gesture"] = "tap,slide"; break;
        }
        var text = attack switch
        {
            "oversized" => doc.ToJsonString() + new string(' ', 4 * 1024 * 1024),
            "unicode" => "{\"schemaVersion\":2,\"global\":\"\\ud800\"}",
            "malformed" => "{",
            "duplicateProperty" => "{\"schemaVersion\":2," + doc.ToJsonString()[1..],
            _ => doc.ToJsonString()
        };
        await File.WriteAllTextAsync(Portable, text);
        var result = await manager.ImportAsync(Portable);
        Assert.NotEqual(ConfigurationStatus.Success, result.Status);
        Assert.NotEmpty(result.Diagnostics);
        Assert.Null(result.Configuration);
        Assert.Same(before, manager.GetCurrent());
        Assert.Equal(original, await File.ReadAllBytesAsync(files.PrimaryPath));
    }

    [Fact]
    public async Task MachinePathInALabelBlocksExportWithoutWriting()
    {
        var config = manager.GetCurrent();
        manager.Apply(config with { DefaultProfile = config.DefaultProfile with { DisplayName = @"D:\private\app" } });
        Assert.Equal(ConfigurationStatus.InvalidConfiguration, (await manager.ExportAsync(Portable)).Status);
        Assert.False(File.Exists(Portable));
    }

    [Fact]
    public async Task ExternalWriterDuringReviewCannotBeOverwrittenByAStaleCommit()
    {
        Assert.Equal(ConfigurationStatus.NotFound, (await manager.ReloadAsync()).Status);
        var original = manager.GetCurrent();
        var other = original with { Global = original.Global with { StartMinimized = true } };
        var service = new ConfigurationService(files);
        Assert.Equal(ConfigurationStatus.Success, (await service.SaveAsync(other)).Status);
        var stale = await manager.ApplyAndSaveIfCurrentAsync(original, original);
        Assert.Equal(ConfigurationStatus.Conflict, stale.Status);
        Assert.Same(original, manager.GetCurrent());
        Assert.False(File.Exists(files.BackupPath));
        Assert.Equal(ConfigurationStatus.Success, (await manager.ReloadAsync()).Status);
        var reviewed = manager.GetCurrent();
        Assert.True(reviewed.Global.StartMinimized);
        Assert.Equal(ConfigurationStatus.Success, (await service.SaveAsync(original)).Status);
        Assert.Equal(ConfigurationStatus.Conflict, (await manager.ApplyAndSaveIfCurrentAsync(other, reviewed)).Status);
        Assert.False((await service.LoadAsync()).Configuration!.Global.StartMinimized);
    }

    public async ValueTask DisposeAsync()
    {
        await runner.DisposeAsync();
        root.Delete(true);
    }
}
