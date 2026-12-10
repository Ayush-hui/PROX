using System.Globalization;
using System.Text.Json;

namespace Prox;

internal sealed record LauncherLocation(string Directory, int Port, bool Adopt);

internal sealed record LauncherOptions(string? BackendDirectory, int? Port, bool Show, bool SetupExit)
{
    private const int DefaultPort = 8317;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static LauncherOptions Parse(string[] args)
    {
        string? directory = null;
        int? port = null;
        bool show = false;
        bool setupExit = false;
        for (int index = 0; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--backend-dir" when directory is null && index + 1 < args.Length &&
                    !string.IsNullOrWhiteSpace(args[index + 1]) && !args[index + 1].StartsWith("--", StringComparison.Ordinal):
                    directory = Path.GetFullPath(args[++index]);
                    break;
                case "--port" when port is null && index + 1 < args.Length &&
                    int.TryParse(args[index + 1], NumberStyles.None, CultureInfo.InvariantCulture, out int value) &&
                    value is >= 1 and <= 65535:
                    port = value;
                    index++;
                    break;
                case "--show" when !show:
                    show = true;
                    break;
                case "--setup-exit" when !setupExit:
                    setupExit = true;
                    break;
                default:
                    throw Usage();
            }
        }
        if (show && setupExit) throw Usage();
        return new LauncherOptions(directory, port, show, setupExit);
    }

    public LauncherLocation ResolveLocation(string localAppData)
    {
        if (BackendDirectory is { } explicitDirectory)
            return new LauncherLocation(explicitDirectory, Port ?? DefaultPort, Adopt: true);

        var appData = Path.Combine(localAppData, "PROX");
        var settingsFile = Path.Combine(appData, "launcher.json");
        var settings = File.Exists(settingsFile)
            ? JsonSerializer.Deserialize<SavedLocation>(File.ReadAllText(settingsFile), Json)
                ?? throw new InvalidDataException("The PROX launcher settings are empty.")
            : null;
        if (settings?.Port is < 1 or > 65535 ||
            (settings?.BackendDirectory is { } savedDirectory && !Path.IsPathFullyQualified(savedDirectory)))
            throw new InvalidDataException("Check the backend directory and port in the PROX launcher settings.");
        return new LauncherLocation(settings?.BackendDirectory ?? Path.Combine(appData, "backend"),
            Port ?? settings?.Port ?? DefaultPort, Adopt: settings?.BackendDirectory is not null);
    }

    private static ArgumentException Usage() =>
        new("Usage: PROX.exe [--backend-dir DIRECTORY] [--port PORT] [--show | --setup-exit]");

    private sealed record SavedLocation(string? BackendDirectory, int? Port);
}
