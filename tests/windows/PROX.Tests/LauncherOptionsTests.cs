using Prox;
using Xunit;

namespace Prox.Tests;

public sealed class LauncherOptionsTests
{
    [Fact]
    public void ReadsMigratedLocationWithoutChangingTheUserDataPath()
    {
        var temporary = Directory.CreateTempSubdirectory("prox-options-");
        try
        {
            var appData = Directory.CreateDirectory(Path.Combine(temporary.FullName, "PROX"));
            var custom = Path.Combine(temporary.FullName, "Existing proxy");
            File.WriteAllText(Path.Combine(appData.FullName, "launcher.json"),
                System.Text.Json.JsonSerializer.Serialize(new { backendDirectory = custom, port = 8487 }));

            var launcher = LauncherOptions.Parse([]);
            Assert.Equal(new LauncherLocation(custom, 8487, Adopt: true), launcher.ResolveLocation(temporary.FullName));
        }
        finally
        {
            temporary.Delete(recursive: true);
        }
    }

    [Fact]
    public void ExplicitFixtureHasItsOwnLocationAndDoesNotReadInstalledSettings()
    {
        var directory = Path.GetFullPath("test profile");
        var launcher = LauncherOptions.Parse(["--port", "8401", "--backend-dir", directory, "--setup-exit"]);
        Assert.Equal(new LauncherLocation(directory, 8401, Adopt: true), launcher.ResolveLocation("unused"));
        Assert.True(launcher.SetupExit);
        Assert.False(launcher.Show);
    }

    [Theory]
    [InlineData("--port", "0")]
    [InlineData("--port", "65536")]
    [InlineData("--backend-dir", "--show")]
    [InlineData("--show", "--setup-exit")]
    public void RejectsInvalidOrConflictingArguments(params string[] args)
    {
        Assert.Throws<ArgumentException>(() => LauncherOptions.Parse(args));
    }
}
