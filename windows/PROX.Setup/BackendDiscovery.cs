using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using YamlDotNet.RepresentationModel;

namespace PROX.Setup;

internal static class BackendDiscovery
{
    private const string Executable = "cli-proxy-api.exe";

    public static BackendLocation? Find(InstallPaths paths)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var directory in Candidates(paths))
        {
            try
            {
                if (!Path.IsPathFullyQualified(directory)) continue;
                var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
                if (!seen.Add(path) || !ContainsInstallation(path)) continue;
                if (ReadPort(path) is { } port) return new BackendLocation(path, port);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        return null;
    }

    public static bool ContainsInstallation(string folder) => Path.IsPathFullyQualified(folder) &&
        File.Exists(Path.Combine(folder, Executable)) && File.Exists(Path.Combine(folder, "config.yaml"));

    public static int? ReadPort(string directory)
    {
        try
        {
            using var file = File.OpenText(Path.Combine(directory, "config.yaml"));
            if (file.BaseStream.Length > 8 * 1024 * 1024) return null;
            var yaml = new YamlStream();
            yaml.Load(file);
            if (yaml.Documents.Count != 1 || yaml.Documents[0].RootNode is not YamlMappingNode root) return null;
            if (!root.Children.TryGetValue(new YamlScalarNode("server"), out var server)) return InstallPaths.DefaultPort;
            if (server is not YamlMappingNode settings) return null;
            if (!settings.Children.TryGetValue(new YamlScalarNode("port"), out var port)) return InstallPaths.DefaultPort;
            return port is YamlScalarNode scalar &&
                int.TryParse(scalar.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var value) &&
                value is >= 1 and <= 65535 ? value : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or YamlDotNet.Core.YamlException)
        {
            return null;
        }
    }

    private static IEnumerable<string> Candidates(InstallPaths paths)
    {
        foreach (var process in Process.GetProcessesByName("cli-proxy-api"))
        {
            using (process)
            {
                string? folder;
                try { folder = Path.GetDirectoryName(process.MainModule?.FileName); }
                catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
                { folder = null; }
                if (folder is not null) yield return folder;
            }
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var programs = new[] { Path.Combine(paths.LocalData, "Programs"), paths.LocalData,
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), home };
        foreach (var root in programs.Where(Path.IsPathFullyQualified))
        {
            yield return Path.Combine(root, "CLIProxyAPI");
            yield return Path.Combine(root, ".cli-proxy-api");
        }

        foreach (var entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            var folder = Environment.ExpandEnvironmentVariables(entry.Trim().Trim('"'));
            if (!Path.IsPathFullyQualified(folder)) continue;
            var file = Path.Combine(folder, Executable);
            if (!File.Exists(file)) continue;
            yield return folder;
            string? target;
            try { target = Path.GetDirectoryName(File.ResolveLinkTarget(file, returnFinalTarget: true)?.FullName); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { target = null; }
            if (target is not null) yield return target;
        }

        string?[] roots = [Downloads(), Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Path.Combine(paths.LocalData, "Microsoft", "WinGet", "Packages")];
        foreach (var root in roots.OfType<string>().Where(Path.IsPathFullyQualified))
        {
            yield return root;
            string[] matches;
            try { matches = Directory.GetDirectories(root, "*CLIProxyAPI*"); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { continue; }
            foreach (var folder in matches.OrderByDescending(Directory.GetLastWriteTimeUtc).Take(30)) yield return folder;
        }
    }

    private static string? Downloads()
    {
        var folder = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        var result = SHGetKnownFolderPath(in folder, 0x4000, IntPtr.Zero, out var path);
        try { return result == 0 ? Marshal.PtrToStringUni(path) : null; }
        finally { Marshal.FreeCoTaskMem(path); }
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetKnownFolderPath(in Guid folder, uint flags, IntPtr token, out IntPtr path);
}
