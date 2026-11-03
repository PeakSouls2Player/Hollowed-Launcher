using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Health;

namespace DSCollection.Cli;

/// <summary><c>dsc health</c>: the launcher's pre-travel health check (<see cref="HealthCheck"/>) from the command line. Read-only.</summary>
public static class HealthCommand
{
    public const string Usage = """
          dsc health [--data DIR] [--settings FILE] [--boot-dll FILE]

          The pre-travel health check, the same as Settings > Health check in the launcher: each game's files, the
          Collection mods (DS2's regulation under 0x9FFFE0 included), dscboot.dll's FromSoftware server block, Steam's
          offline mode and the saves, each failing line with its fix. Reads only: nothing is mounted or started, and the only
          write is pointing a stale Steam ActiveProcess record at the running steam.exe (see SteamRecord).
          --data DIR      the launcher folder (default %LocalAppData%\DSCollection, or DSC_DATA_DIR when it is set)
          --settings FILE launcher.json to check (default <data>\launcher.json)
          --boot-dll FILE the dscboot.dll to check (default: where the launcher looks, then the repo's prebuilt copy)
          Exit codes: 0 all fine or only warnings, 1 usage, 5 a check failed (Travel would be refused).
        """;

    public static int Run(string[] args, TextWriter o, TextWriter e)
    {
        if (args.Skip(1).Any(x => x is "-h" or "--help")) { o.WriteLine("Usage:\n" + Usage); return ExitCodes.Ok; }
        try
        {
            var a = CliArgs.Parse(args, 1, new HashSet<string> { "--data", "--settings", "--boot-dll" }, new HashSet<string>());
            if (a.Positional.Count > 0) throw new CliException(ExitCodes.Usage, $"unexpected '{string.Join(" ", a.Positional)}'");
            string data = a.Value("--data") ?? LauncherSettings.DefaultDirectory;
            var settings = LauncherSettings.Load(a.Value("--settings") ?? Path.Combine(data, "launcher.json"));
            string? dll = a.Value("--boot-dll")
                ?? HealthCheck.FindBootDll(settings, data, DataFiles.FindUp(Path.Combine("native", "AutoBoot", "prebuilt", "dscboot.dll")));
            var report = HealthCheck.Run(new HealthCheckOptions { Settings = settings, BootDll = dll, DataDirectory = data });
            o.Write(HealthCheck.Format(report));
            return report.Worst == HealthStatus.Fail ? ExitCodes.Refused : ExitCodes.Ok;
        }
        catch (CliException ex)
        {
            e.WriteLine($"dsc health: {ex.Message}");
            return ex.ExitCode;
        }
    }
}
