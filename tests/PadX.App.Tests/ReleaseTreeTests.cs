using PadX.Setup;
using Xunit;

namespace PadX.App.Tests;

public sealed class ReleaseTreeTests : IDisposable
{
    private readonly DirectoryInfo work = Directory.CreateTempSubdirectory("PadX setup tests ");
    private string Live => Path.Combine(work.FullName, "Programs", "PadX");
    private string Stage => Live + ".stage";
    private string Previous => Live + ".previous";

    private static string Create(string root, string version)
    {
        Directory.CreateDirectory(Path.Combine(root, "reader"));
        foreach (var name in new[] { "PadX.App.exe", "PadX.App.dll", "PadX-Uninstall.exe",
                     "reader/PadX.Reader.dll", "reader/PadX.Reader.exe" })
            File.WriteAllText(Path.Combine(root, name), version);
        return ReleaseTree.Seal(root);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InstallRetriesLockedStagingFolderWithoutRepeatingRegistration(bool upgrade)
    {
        if (!OperatingSystem.IsWindows()) return;
        var old = upgrade ? Create(Live, "old") : null;
        var next = Create(Stage, "new");
        using var held = File.OpenRead(Path.Combine(Stage, "reader", "PadX.Reader.exe"));
        int registrations = 0;
        ReleaseTree.Swap(Live, Stage, Previous, () => registrations++, held.Dispose);
        Assert.False(held.CanRead);
        Assert.Equal(1, registrations);
        Assert.False(Directory.Exists(Stage));
        ReleaseTree.Verify(Live, next);
        if (upgrade) ReleaseTree.Verify(Previous, old);
        else Assert.False(Directory.Exists(Previous));
    }

    [Fact]
    public void UninstallRetriesLockedFolderBeforeRegisteringOnce()
    {
        if (!OperatingSystem.IsWindows()) return;
        var receipt = Create(Live, "installed");
        using var held = File.OpenRead(Path.Combine(Live, "PadX.App.dll"));
        int registrations = 0;
        ReleaseTree.Swap(Live, null, Previous, () => registrations++, held.Dispose);
        Assert.False(held.CanRead);
        Assert.Equal(1, registrations);
        ReleaseTree.Verify(Previous, receipt);
    }

    [Fact]
    public void UpgradeSwapsCompleteBundlesAndUninstallKeepsPreferences()
    {
        var data = Path.Combine(work.FullName, "PadX", "Presets");
        Directory.CreateDirectory(data);
        var preset = Path.Combine(data, "saved.preset");
        File.WriteAllText(preset, "preserve");
        var first = Create(Live, "old");
        var next = Create(Stage, "new");
        ReleaseTree.Swap(Live, Stage, Previous, () => ReleaseTree.Verify(Live, next));
        ReleaseTree.Remove(Previous, first);
        Assert.Equal("new", File.ReadAllText(Path.Combine(Live, "reader/PadX.Reader.dll")));
        ReleaseTree.Swap(Live, null, Previous, () => { });
        ReleaseTree.Remove(Previous, next);
        Assert.False(Directory.Exists(Live));
        Assert.False(Directory.Exists(Previous));
        Assert.Equal("preserve", File.ReadAllText(preset));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RegistrationFailureRestoresOriginalInstallation(bool upgrade)
    {
        var first = Create(Live, "first");
        if (upgrade) Create(Stage, "second");
        Assert.Throws<UnauthorizedAccessException>(() => ReleaseTree.Swap(Live, upgrade ? Stage : null,
            Previous, () => throw new UnauthorizedAccessException()));
        ReleaseTree.Verify(Live, first);
        Assert.False(Directory.Exists(Previous));
    }

    [Theory]
    [InlineData("unrelated.txt")]
    [InlineData("reader/PadX.Reader.exe")]
    [InlineData(".padx-release")]
    public void ForeignOrModifiedContentsPreventDeletion(string name)
    {
        var receipt = Create(Live, "first");
        var path = Path.Combine(Live, name);
        File.WriteAllText(path, "keep");
        Assert.Throws<IOException>(() => ReleaseTree.Remove(Live, receipt));
        Assert.Equal("keep", File.ReadAllText(path));
        Assert.True(File.Exists(Path.Combine(Live, "PadX.App.exe")));
    }

    [Fact]
    public void IncompletePayloadCannotBeSealed()
    {
        Directory.CreateDirectory(Stage);
        Assert.Throws<IOException>(() => ReleaseTree.Seal(Stage));
        Assert.False(File.Exists(Path.Combine(Stage, ReleaseTree.Receipt)));
    }

    public void Dispose() => work.Delete(true);
}
