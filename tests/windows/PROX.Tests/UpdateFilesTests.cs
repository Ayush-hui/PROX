using Prox.Windows;
using Xunit;

public sealed class UpdateFilesTests
{
    [Fact]
    public void RecoveryCleanupRemovesAbandonedStagesAndPreservesActiveAndUnknownFiles()
    {
        var root = Directory.CreateTempSubdirectory("prox-stages-test-");
        try
        {
            var old = Stage(root);
            var unrelated = Stage(root);
            File.WriteAllText(Path.Combine(unrelated, "another-app.txt"), "Preserve me.");
            var live = Stage(root);

            using var updateLock = UpdateFiles.TakeLock(root.FullName);
            Assert.Throws<IOException>(() => UpdateFiles.TakeLock(root.FullName));
            using (File.Open(Path.Combine(live, UpdateFiles.OwnerName), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                UpdateFiles.CleanStages(root.FullName);
                Assert.False(Directory.Exists(old));
                Assert.True(File.Exists(Path.Combine(live, "setup.exe")));
                Assert.True(File.Exists(Path.Combine(unrelated, "another-app.txt")));
            }

            UpdateFiles.CleanStages(root.FullName);
            Assert.False(Directory.Exists(live));
        }
        finally { root.Delete(recursive: true); }
    }

    private static string Stage(DirectoryInfo root)
    {
        var stage = root.CreateSubdirectory($"{UpdateFiles.StagePrefix}{Guid.NewGuid():N}").FullName;
        File.WriteAllText(Path.Combine(stage, UpdateFiles.OwnerName), "");
        File.WriteAllText(Path.Combine(stage, "setup.exe"), "Incomplete download.");
        return stage;
    }
}
