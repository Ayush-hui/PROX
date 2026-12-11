using System.Collections.Concurrent;
using System.Net;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using Prox;
using Xunit;

public sealed class UpdateChecksTests
{
    [Fact]
    public async Task ChecksBothProductsOnceAndOnlyRepeatsAProductWhenDueOrRequested()
    {
        var directory = Directory.CreateTempSubdirectory("prox-checks-test-");
        try
        {
            var file = Path.Combine(directory.FullName, "checks.json");
            using var github = new GitHubFixture();
            using var http = new HttpClient(github);
            var releases = new ReleaseSource(http);
            using (var checks = new UpdateChecks(file, Machine.Amd64, releases))
            {
                var launch = checks.CheckDueAsync();
                Assert.True(checks.Prox.Checking);
                Assert.True(checks.Backend.Checking);
                await checks.CheckDueAsync();
                github.Resume.TrySetResult();
                await launch;
                Assert.Equal("v0.1.2", checks.Prox.Latest);
                Assert.Equal("v8.1.20", checks.Backend.Latest);
                Assert.NotNull(checks.Prox.LastChecked);
                Assert.NotNull(checks.Backend.LastChecked);
            }
            using (var restarted = new UpdateChecks(file, Machine.Amd64, releases))
            {
                await restarted.CheckDueAsync();
                Assert.Equal(1, github.Calls[GitHubFixture.Prox]);
                Assert.Equal(1, github.Calls[GitHubFixture.Backend]);
                github.FailProx = true;
                await restarted.CheckAsync(prox: true);
                Assert.True(restarted.Prox.Failed);
                Assert.Equal("v0.1.2", restarted.Prox.Latest);
                Assert.Equal(2, github.Calls[GitHubFixture.Prox]);
                Assert.Equal(1, github.Calls[GitHubFixture.Backend]);
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void NoTimestampAndSixHoursOfDowntimeAreDue()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.True(UpdateChecks.IsDue(null, now));
        Assert.False(UpdateChecks.IsDue(now.AddHours(-6).AddSeconds(1), now));
        Assert.True(UpdateChecks.IsDue(now.AddHours(-6), now));
        Assert.True(UpdateChecks.IsDue(now.AddDays(-2), now));
    }

    private sealed class GitHubFixture : HttpMessageHandler
    {
        internal const string Prox = "Ayush-hui/PROX";
        internal const string Backend = "router-for-me/CLIProxyAPI";
        public ConcurrentDictionary<string, int> Calls { get; } = new();
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool FailProx { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            bool prox = request.RequestUri!.AbsolutePath.Contains(Prox, StringComparison.Ordinal);
            var repository = prox ? Prox : Backend;
            Calls.AddOrUpdate(repository, 1, (_, current) => current + 1);
            await Resume.Task.WaitAsync(cancellationToken);
            if (prox && FailProx) return new HttpResponseMessage(HttpStatusCode.BadGateway);
            var tag = prox ? "v0.1.2" : "v8.1.20";
            string[] names = prox ? ["PROX-Setup-v0.1.2-x64.exe"] : ["CLIProxyAPI_8.1.20_windows_amd64.zip", "checksums.txt"];
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new
                {
                    tag_name = tag,
                    assets = names.Select(name => new
                    {
                        name,
                        size = 1024,
                        browser_download_url = $"https://github.com/{repository}/releases/download/{tag}/{name}",
                    }),
                })),
            };
        }
    }
}
