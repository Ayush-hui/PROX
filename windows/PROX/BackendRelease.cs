using System.IO.Compression;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Prox;

internal sealed record BackendRelease(string Tag, Version Version, ReleaseAsset Archive, ReleaseAsset Checksums);
internal sealed record ProxRelease(string Tag, Version Version, ReleaseAsset Installer);

internal sealed record ReleaseAsset(string Name, long Size, string? Digest,
    [property: JsonPropertyName("browser_download_url")] string DownloadUrl);

internal sealed class ReleaseSource(HttpClient http)
{
    private const string Repository = "router-for-me/CLIProxyAPI";
    private const string ProxRepository = "Ayush-hui/PROX";
    private const long MaxArchiveBytes = 256L * 1024 * 1024;
    private const int MaxManifestBytes = 64 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record ReleaseInfo([property: JsonPropertyName("tag_name")] string Tag,
        bool Draft, bool Prerelease, ReleaseAsset[] Assets);

    public async Task<BackendRelease> LatestAsync(Machine machine, CancellationToken cancellationToken)
    {
        var architecture = machine switch
        {
            Machine.Amd64 => "amd64",
            Machine.Arm64 => "aarch64",
            _ => throw new InvalidDataException("CLIProxyAPI must be a Windows x64 or ARM64 build."),
        };
        var (release, version) = await ReadLatestAsync(Repository, cancellationToken);
        return new BackendRelease(release.Tag, version,
            FindAsset(Repository, release, $"CLIProxyAPI_{version}_windows_{architecture}.zip", MaxArchiveBytes),
            FindAsset(Repository, release, "checksums.txt", MaxManifestBytes));
    }

    public async Task<ProxRelease> LatestProxAsync(Machine machine, CancellationToken cancellationToken)
    {
        var architecture = machine switch
        {
            Machine.Amd64 => "x64",
            Machine.Arm64 => "arm64",
            _ => throw new InvalidDataException("PROX must be a Windows x64 or ARM64 build."),
        };
        var (release, version) = await ReadLatestAsync(ProxRepository, cancellationToken);
        return new ProxRelease(release.Tag, version,
            FindAsset(ProxRepository, release, $"PROX-Setup-{release.Tag}-{architecture}.exe", MaxArchiveBytes));
    }

    public async Task DownloadInstallerAsync(ProxRelease release, string path, CancellationToken cancellationToken)
    {
        if (release.Installer.Digest is not { } digest || !Regex.IsMatch(digest, @"\Asha256:[0-9a-fA-F]{64}\z"))
            throw new InvalidDataException("GitHub did not provide a SHA-256 digest for the PROX installer.");
        await DownloadAsync(release.Installer, path, cancellationToken, digest[7..]);
    }

    private async Task<(ReleaseInfo Release, Version Version)> ReadLatestAsync(
        string repository, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repository}/releases/latest");
        request.Headers.UserAgent.ParseAdd("PROX-Windows");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(2 * 1024 * 1024, cancellationToken);
        var release = JsonSerializer.Deserialize<ReleaseInfo>(await response.Content.ReadAsStringAsync(cancellationToken), Json);
        if (release is null || release.Assets is null || release.Draft || release.Prerelease ||
            ParseVersion(release.Tag) is not { } version)
            throw new InvalidDataException("GitHub did not return a stable release.");
        return (release, version);
    }

    public async Task StageAsync(BackendRelease release, Machine machine, string stagingDir, CancellationToken cancellationToken)
    {
        var manifest = Path.Combine(stagingDir, "checksums.txt");
        var archive = Path.Combine(stagingDir, "release.zip");
        await DownloadAsync(release.Checksums, manifest, cancellationToken);
        var expected = FindChecksum(await File.ReadAllLinesAsync(manifest, cancellationToken), release.Archive.Name);
        RequireDigest(release.Archive.Digest, expected);
        await DownloadAsync(release.Archive, archive, cancellationToken, expected);

        using var package = ZipFile.OpenRead(archive);
        var entries = package.Entries.Where(entry => entry.FullName == "cli-proxy-api.exe").ToArray();
        if (entries.Length != 1 || entries[0].Length <= 0 || entries[0].Length > MaxArchiveBytes)
            throw new InvalidDataException("The verified ZIP must contain one CLIProxyAPI executable.");
        var executable = Path.Combine(stagingDir, "candidate.exe");
        entries[0].ExtractToFile(executable);
        if (ReadMachine(executable) != machine)
            throw new InvalidDataException("The downloaded CLIProxyAPI executable has the wrong architecture.");
        File.Move(executable, Path.Combine(stagingDir, "cli-proxy-api.exe"));
    }

    internal static Machine ReadMachine(string path)
    {
        using var reader = new PEReader(File.OpenRead(path));
        return reader.PEHeaders.PEHeader is null
            ? throw new InvalidDataException("The CLIProxyAPI file is not a Windows executable.")
            : reader.PEHeaders.CoffHeader.Machine;
    }

    internal static Version? ParseVersion(string? value) =>
        value is not null && Regex.IsMatch(value, @"\Av?\d+\.\d+\.\d+\z") &&
        Version.TryParse(value.TrimStart('v'), out var version) ? version : null;

    internal static string FindChecksum(IEnumerable<string> lines, string name)
    {
        var hashes = lines.Select(line => line.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries))
            .Where(parts => parts.Length == 2 && parts[1].Trim().TrimStart('*') == name)
            .Select(parts => parts[0]).ToArray();
        return hashes.Length == 1 && Regex.IsMatch(hashes[0], @"\A[0-9a-fA-F]{64}\z")
            ? hashes[0] : throw new InvalidDataException("The official manifest is missing a unique archive checksum.");
    }

    private static ReleaseAsset FindAsset(string repository, ReleaseInfo release, string name, long maxSize)
    {
        var assets = release.Assets.Where(asset => asset is not null && asset.Name == name).ToArray();
        var url = $"https://github.com/{repository}/releases/download/{release.Tag}/{name}";
        if (assets.Length != 1 || assets[0].DownloadUrl != url || assets[0].Size <= 0 || assets[0].Size > maxSize)
            throw new InvalidDataException("The release is missing the expected official Windows assets.");
        return assets[0];
    }

    private async Task DownloadAsync(ReleaseAsset asset, string path, CancellationToken cancellationToken, string? expected = null)
    {
        using var response = await http.GetAsync(asset.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var output = File.Create(path);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[64 * 1024];
        long bytes = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken)) != 0)
        {
            bytes += read;
            if (bytes > asset.Size) throw new InvalidDataException("The release download exceeded its published size.");
            hash.AppendData(buffer, 0, read);
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
        var actual = Convert.ToHexString(hash.GetHashAndReset());
        if (bytes != asset.Size || (expected is not null && !actual.Equals(expected, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("The release download failed SHA-256 or size verification.");
        RequireDigest(asset.Digest, actual);
    }

    private static void RequireDigest(string? digest, string hash)
    {
        if (digest is not null && !digest.Equals($"sha256:{hash}", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The GitHub asset digest did not match the release checksum.");
    }
}
