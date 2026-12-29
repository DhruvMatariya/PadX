using System.Text.Json;
using PadX.Core.Configuration;
using Xunit;

namespace PadX.Core.Tests;

public sealed class SecurityTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("padx-security-");
    public void Dispose() => root.Delete(true);

    [Fact]
    public async Task OversizedPrimaryCannotBeReplacedByBackupSaveOrReset()
    {
        var storage = new FileConfigurationStorage(root.FullName);
        var service = new ConfigurationService(storage);
        var valid = PadXConfiguration.CreateDefault();
        Assert.Equal(ConfigurationStatus.Success, (await service.SaveAsync(valid)).Status);
        File.Copy(storage.PrimaryPath, storage.BackupPath);
        var backup = await File.ReadAllBytesAsync(storage.BackupPath);
        using (var file = File.OpenWrite(storage.PrimaryPath))
            file.SetLength(ConfigurationService.LocalByteLimit + 1L);
        foreach (var result in new[] { await service.LoadAsync(), await service.SaveAsync(valid),
            await service.InitializeDefaultAsync() })
        {
            Assert.Equal(ConfigurationStatus.IoFailure, result.Status);
            Assert.Null(result.Configuration);
        }
        Assert.Equal(ConfigurationService.LocalByteLimit + 1L, new FileInfo(storage.PrimaryPath).Length);
        Assert.Equal(backup, await File.ReadAllBytesAsync(storage.BackupPath));
        await Assert.ThrowsAsync<InvalidDataException>(() => LegacyConfiguration.ReadAsync(storage.PrimaryPath));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("{\"version\":1,\"zones\":[],\"profiles\":[],\"version\":1}")]
    [InlineData("{\"version\":1,\"zones\":[],\"profiles\":[],\"command\":\"ignored\"}")]
    [InlineData("{\"version\":2,\"zones\":[],\"profiles\":[]}")]
    [InlineData("{\"version\":1,\"zones\":[{\"id\":\"x\",\"w\":2,\"h\":1}],\"profiles\":[]}")]
    public async Task InvalidLegacyDocumentIsRejectedWithoutWriting(string json)
    {
        var path = Path.Combine(root.FullName, "settings.json");
        await File.WriteAllTextAsync(path, json);
        var failure = await Record.ExceptionAsync(() => LegacyConfiguration.ReadAsync(path));
        Assert.True(failure is JsonException or InvalidDataException);
        Assert.Equal(json, await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task V1PreservesCustomSettingsAndRejectsNonFiniteNumbers()
    {
        var path = Path.Combine(root.FullName, "settings.json");
        var json = JsonSerializer.Serialize(DefaultSlideConfiguration.Create(), JsonSerializerOptions.Web);
        await File.WriteAllTextAsync(path, json);
        Assert.Equal(json, JsonSerializer.Serialize(await LegacyConfiguration.ReadAsync(path), JsonSerializerOptions.Web));
        await File.WriteAllTextAsync(path, json.Replace("\"type\":\"brightness\"", "\"type\":\"brightness\",\"sensitivity\":1e999"));
        await Assert.ThrowsAsync<InvalidDataException>(() => LegacyConfiguration.ReadAsync(path));
    }

    [Fact]
    public async Task ControlCharactersInZoneIdsCannotReachTheSavedStream()
    {
        var storage = new FileConfigurationStorage(root.FullName);
        var service = new ConfigurationService(storage);
        var config = PadXConfiguration.CreateDefault();
        await service.SaveAsync(config);
        var original = await File.ReadAllBytesAsync(storage.PrimaryPath);
        var zone = config.DefaultProfile.Zones[0];
        var bad = zone with { Geometry = zone.Geometry with { Id = "zone\nsecond line" } };
        var result = await service.SaveAsync(config with { DefaultProfile = config.DefaultProfile with { Zones = [bad] } });
        Assert.Equal(ConfigurationStatus.InvalidConfiguration, result.Status);
        Assert.Equal(original, await File.ReadAllBytesAsync(storage.PrimaryPath));
    }

    [Fact]
    public async Task OversizedLinesAreNeverPartiallyInterpretedAndNextLineSurvivesDrain()
    {
        var input = new ProtocolLines(new StringReader(new string('a', 10000) + "\nOK\r\n"), 8);
        Assert.Equal("[Oversized output discarded]", await input.ReadAsync(default, drainOverflow: true));
        Assert.Equal("OK", await input.ReadAsync(default));
        Assert.Null(await input.ReadAsync(default));
        foreach (var invalid in new[] { "COMMIT 1", new string('x', 200) + "\n" })
        {
            var reader = new ProtocolLines(new StringReader(invalid), 96);
            await Assert.ThrowsAsync<InvalidDataException>(() => reader.ReadAsync(default).AsTask());
        }
    }

    [Fact]
    public void ReplayRejectsDuplicateOrOversizedRecordsBeforeDispatch()
    {
        foreach (var input in new[] { new string(' ', 4 * 1024 * 1024 + 1),
            """{"kind":"capture","version":1,"version":1}""" })
        {
            int emitted = 0;
            Assert.Throws<InvalidDataException>(() =>
                PadX.Input.Processing.CaptureLog.Replay(new StringReader(input), _ => emitted++));
            Assert.Equal(0, emitted);
        }
    }

    [Fact]
    public void KeyReleaseFailureStillReleasesOtherPressedModifiers()
    {
        var released = new List<int>();
        Assert.Throws<InvalidOperationException>(() => new KeyboardShortcut("S", "Ctrl+Shift").Dispatch(
            _ => false, (key, down) =>
            {
                if (!down) released.Add(key);
                return down || key != 16;
            }));
        Assert.Equal([83, 16, 16, 17], released);
    }
}
