using System.Reflection.PortableExecutable;
using System.Text.Json;

namespace Prox;

internal sealed record ReleaseCheck(DateTimeOffset? LastChecked = null, string? Latest = null,
    bool Checking = false, bool Failed = false);

internal sealed record SavedChecks(ReleaseCheck Prox, ReleaseCheck Backend);

internal sealed class UpdateChecks : IDisposable
{
    internal static readonly TimeSpan Interval = TimeSpan.FromHours(6);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string file;
    private readonly Machine machine;
    private readonly ReleaseSource source;
    private readonly object gate = new();
    private readonly CancellationTokenSource closing = new();
    private bool disposed;

    public UpdateChecks(string file, Machine machine, ReleaseSource source)
    {
        this.file = file;
        this.machine = machine;
        this.source = source;
        var saved = Load();
        Prox = saved?.Prox ?? new ReleaseCheck();
        Backend = saved?.Backend ?? new ReleaseCheck();
    }

    public ReleaseCheck Prox { get; private set; }
    public ReleaseCheck Backend { get; private set; }

    public static bool IsDue(DateTimeOffset? last, DateTimeOffset now) =>
        last is null || last > now || now - last >= Interval;

    public Task CheckDueAsync() => Task.WhenAll(CheckAsync(prox: true, force: false), CheckAsync(prox: false, force: false));

    public async Task CheckAsync(bool prox, bool force = true)
    {
        ReleaseCheck state;
        CancellationTokenSource deadline;
        lock (gate)
        {
            state = prox ? Prox : Backend;
            if (disposed || state.Checking || (!force && !IsDue(state.LastChecked, DateTimeOffset.UtcNow))) return;
            Write(prox, state with { Checking = true, Failed = false });
            deadline = CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
            deadline.CancelAfter(TimeSpan.FromSeconds(20));
        }

        ReleaseCheck completed;
        using (deadline)
        {
            try
            {
                var latest = prox ? (await source.LatestProxAsync(machine, deadline.Token)).Tag
                    : (await source.LatestAsync(machine, deadline.Token)).Tag;
                completed = new ReleaseCheck(DateTimeOffset.UtcNow, latest);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or HttpRequestException or JsonException or OperationCanceledException)
            {
                completed = state with { LastChecked = DateTimeOffset.UtcNow, Failed = true };
            }
        }
        lock (gate)
        {
            if (disposed) return;
            Write(prox, completed);
            Save();
        }
    }

    private void Write(bool prox, ReleaseCheck state)
    {
        if (prox) Prox = state;
        else Backend = state;
    }

    private SavedChecks? Load()
    {
        try
        {
            if (!File.Exists(file)) return null;
            var saved = JsonSerializer.Deserialize<SavedChecks>(File.ReadAllText(file), Json);
            return saved?.Prox is not null && saved.Backend is not null
                ? new SavedChecks(saved.Prox with { Checking = false }, saved.Backend with { Checking = false }) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private void Save()
    {
        var temporary = file + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            // The other release check can still be in flight. Only its last completed attempt is persisted.
            var saved = new SavedChecks(Prox with { Checking = false }, Backend with { Checking = false });
            File.WriteAllText(temporary, JsonSerializer.Serialize(saved, Json));
            File.Move(temporary, file, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            closing.Cancel();
            closing.Dispose();
        }
    }
}
