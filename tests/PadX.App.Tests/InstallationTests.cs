using System.Reflection;
using System.Reflection.Emit;
using PadX.App.Services;
using Xunit;

namespace PadX.App.Tests;

public sealed class InstallationTests
{
    [Fact]
    public void OnlySameFolderAndBuildShareActivationWhileReaderFollowsTheFolder()
    {
        var build = Guid.NewGuid();
        var first = Path.GetFullPath("PadX old");
        var moved = Path.GetFullPath("PadX new");
        var channel = InstanceGate.ActivationName(first, build);
        Assert.Equal(channel, InstanceGate.ActivationName(first + Path.DirectorySeparatorChar, build));
        Assert.NotEqual(channel, InstanceGate.ActivationName(moved, build));
        Assert.NotEqual(channel, InstanceGate.ActivationName(first, Guid.NewGuid()));
        Assert.Equal(Path.Combine(moved, "reader", "PadX.Reader.exe"),
            ReaderProcessManager.Locate(moved, _ => true));
    }

    [Theory]
    [InlineData("PadX.Reader", "1.0.0.0", false)]
    [InlineData("PadX.Reader", "1.1.0.0", false)]
    [InlineData("PadX.Reader", "1.0.0.1", true)]
    [InlineData("PadX.Reader", "2.0.0.0", false)]
    [InlineData("Other", "1.0.0.1", false)]
    public void ChecksManagedMetadataWithoutExecutingReader(string name, string version, bool compatible)
    {
        var root = Directory.CreateTempSubdirectory("PadX bundle ");
        try
        {
            var path = Path.Combine(root.FullName, "PadX.Reader.dll");
            var assembly = new PersistedAssemblyBuilder(new AssemblyName(name) { Version = Version.Parse(version) },
                typeof(object).Assembly);
            assembly.DefineDynamicModule(name);
            assembly.Save(path);
            if (compatible)
                ReaderChildProcess.VerifyReaderAssembly(path);
            else
                Assert.Contains("same ZIP", Assert.Throws<InvalidOperationException>(
                    () => ReaderChildProcess.VerifyReaderAssembly(path)).Message);
        }
        finally { root.Delete(true); }
    }
}
