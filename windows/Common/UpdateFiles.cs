using System.IO;

namespace Prox.Windows;

internal static class UpdateFiles
{
    internal const string PendingName = "PROX.pending.exe";
    internal const string PreviousName = "PROX.previous.exe";
    internal const string StagePrefix = ".prox-update-";
    internal const string OwnerName = "owner.lock";
    private static readonly HashSet<string> StageFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        OwnerName, "setup.exe", "candidate.exe", "helper.exe", "plan.json", "helper.ready", "apply", "cancel",
        "trial.ready", "trial.failed", "restart.ready", "result.done", "result.error",
    };

    internal static FileStream TakeLock(string folder) => File.Open(Path.Combine(folder, ".prox-app-update.lock"),
        FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    internal static bool IsRegularStage(string stage) =>
        IsStageName(Path.GetFileName(stage)) && Directory.Exists(stage) &&
        !File.GetAttributes(stage).HasFlag(FileAttributes.ReparsePoint);

    internal static bool IsStageName(string name) => name.StartsWith(StagePrefix, StringComparison.Ordinal) &&
        Guid.TryParseExact(name[StagePrefix.Length..], "N", out _);

    internal static void CleanStages(string root)
    {
        try
        {
            foreach (var stage in Directory.EnumerateDirectories(root, StagePrefix + "*")) CleanStage(stage);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    internal static void CleanStage(string stage)
    {
        try
        {
            if (!IsRegularStage(stage)) return;
            var marker = Path.Combine(stage, OwnerName);
            if (!File.Exists(marker)) return;
            var files = Directory.GetFileSystemEntries(stage);
            if (files.Any(file => !StageFiles.Contains(Path.GetFileName(file)) ||
                (File.GetAttributes(file) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)) return;
            using (File.Open(marker, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            foreach (var file in files.Where(file => !file.Equals(marker, StringComparison.OrdinalIgnoreCase))) File.Delete(file);
            File.Delete(marker);
            Directory.Delete(stage);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
