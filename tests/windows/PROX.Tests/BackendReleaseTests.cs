using System.IO.Compression;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Prox;
using Xunit;

public sealed class BackendReleaseTests
{
    [Theory]
    [InlineData("verified", true)]
    [InlineData("changed ZIP", false)]
    [InlineData("conflicting digest", false)]
    [InlineData("duplicate manifest entry", false)]
    [InlineData("wrong machine", false)]
    public async Task OnlyAnOfficialVerifiedArchiveProducesACandidate(string scenario, bool stagesExecutable)
    {
        using var archive = new MemoryStream();
        using (var zip = new ZipArchive(archive, ZipArchiveMode.Create, leaveOpen: true))
        {
            zip.CreateEntryFromFile(Environment.ProcessPath!, "cli-proxy-api.exe");
            using var ignored = new StreamWriter(zip.CreateEntry("../never-extract.txt").Open());
            ignored.Write("This file is outside the expected entry.");
        }
        var actualMachine = ReleaseSource.ReadMachine(Environment.ProcessPath!);
        var expectedMachine = scenario == "wrong machine"
            ? actualMachine == Machine.Arm64 ? Machine.Amd64 : Machine.Arm64
            : actualMachine;
        var name = $"CLIProxyAPI_8.1.20_windows_{(expectedMachine == Machine.Arm64 ? "aarch64" : "amd64")}.zip";
        var zipBytes = archive.ToArray();
        var hash = Convert.ToHexString(SHA256.HashData(zipBytes));
        var line = $"{hash}  {name}\n";
        var manifest = Encoding.UTF8.GetBytes(scenario == "duplicate manifest entry" ? line + line : line);
        var digest = scenario == "conflicting digest" ? new string('0', 64) : hash;
        if (scenario == "changed ZIP") zipBytes[0] ^= 1;
        const string assetBase = "https://github.com/router-for-me/CLIProxyAPI/releases/download/v8.1.20/";
        var release = JsonSerializer.SerializeToUtf8Bytes(new
        {
            tag_name = "v8.1.20",
            draft = false,
            prerelease = false,
            assets = new[]
            {
                new { name, size = zipBytes.Length, digest = $"sha256:{digest}", browser_download_url = assetBase + name },
                new { name = "checksums.txt", size = manifest.Length, digest = $"sha256:{Convert.ToHexString(SHA256.HashData(manifest))}", browser_download_url = assetBase + "checksums.txt" },
            },
        });
        using var client = new HttpClient(new ReleaseHandler(new Dictionary<string, byte[]>
        {
            ["https://api.github.com/repos/router-for-me/CLIProxyAPI/releases/latest"] = release,
            [assetBase + name] = zipBytes,
            [assetBase + "checksums.txt"] = manifest,
        }));
        var source = new ReleaseSource(client);
        var selected = await source.LatestAsync(expectedMachine, CancellationToken.None);
        var directory = Directory.CreateTempSubdirectory("prox-update-test-");
        try
        {
            var staging = directory.CreateSubdirectory("staging").FullName;
            var executable = Path.Combine(staging, "cli-proxy-api.exe");
            var stage = () => source.StageAsync(selected, expectedMachine, staging, CancellationToken.None);
            if (stagesExecutable)
            {
                await stage();
                Assert.Equal(SHA256.HashData(File.ReadAllBytes(Environment.ProcessPath!)), SHA256.HashData(File.ReadAllBytes(executable)));
            }
            else
            {
                await Assert.ThrowsAsync<InvalidDataException>(stage);
                Assert.False(File.Exists(executable));
            }
            Assert.DoesNotContain(directory.EnumerateFileSystemInfos(), entry => entry.Name == "never-extract.txt");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("verified")]
    [InlineData("missing digest")]
    [InlineData("wrong digest")]
    public async Task ProxInstallerRequiresTheOfficialArchitectureAssetAndMatchingDigest(string scenario)
    {
        const string tag = "v0.1.2";
        const string assetBase = "https://github.com/Ayush-hui/PROX/releases/download/" + tag + "/";
        const string name = "PROX-Setup-" + tag + "-arm64.exe";
        byte[] installer = [4, 23, 57, 12];
        var digest = scenario switch
        {
            "missing digest" => null,
            "wrong digest" => "sha256:" + new string('0', 64),
            _ => $"sha256:{Convert.ToHexString(SHA256.HashData(installer))}",
        };
        var x64 = name.Replace("arm64", "x64");
        var release = JsonSerializer.SerializeToUtf8Bytes(new
        {
            tag_name = tag,
            assets = new[]
            {
                new { name = x64, size = installer.Length, digest, browser_download_url = assetBase + x64 },
                new { name, size = installer.Length, digest, browser_download_url = assetBase + name },
            },
        });
        using var client = new HttpClient(new ReleaseHandler(new Dictionary<string, byte[]>
        {
            ["https://api.github.com/repos/Ayush-hui/PROX/releases/latest"] = release,
            [assetBase + name] = installer,
        }));
        var source = new ReleaseSource(client);
        var selected = await source.LatestProxAsync(Machine.Arm64, CancellationToken.None);
        Assert.Equal(name, selected.Installer.Name);

        var directory = Directory.CreateTempSubdirectory("prox-installer-test-");
        try
        {
            var setup = Path.Combine(directory.FullName, "setup.exe");
            var download = () => source.DownloadInstallerAsync(selected, setup, CancellationToken.None);
            if (scenario == "verified")
            {
                await download();
                Assert.Equal(installer, File.ReadAllBytes(setup));
            }
            else await Assert.ThrowsAsync<InvalidDataException>(download);
        }
        finally { directory.Delete(recursive: true); }
    }

    private sealed class ReleaseHandler(Dictionary<string, byte[]> results) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(results[request.RequestUri!.AbsoluteUri]),
            });
    }
}
