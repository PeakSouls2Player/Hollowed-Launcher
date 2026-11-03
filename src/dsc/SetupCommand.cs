using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Health;
using DSCollection.Launcher.Model.Setup;

namespace DSCollection.Cli;

/// <summary><c>dsc setup</c>: the first-run setup wizard's scan (<see cref="FirstRunSetup"/>) from the command line.</summary>
public static class SetupCommand
{
    public const string Usage = """
          dsc setup [--data DIR] [--settings FILE] [--boot-dll FILE] [--repair] [--done]

          The first-run setup wizard's checks, the same as the launcher's setup: the three games in every Steam library,
          Steam (installed and running; offline mode is fine), the mods pack, me3 and dscboot.dll (the health check's
          lines), and the problems it can fix. Never starts Steam or a game.
          --repair        apply every repair listed (remember game folders, forget settings that point at nothing,
                          DS3's Cross save, a stale Steam record, move a stray DS3 Mod Engine loader to a quarantine folder)
          --done          record the setup as finished (setup.json), so the launcher does not open it by itself
          Exit codes: 0 ready to play, 1 usage, 5 not ready (no game found, or Steam not installed).
        """;

    public static int Run(string[] args, TextWriter o, TextWriter e)
    {
        if (args.Skip(1).Any(x => x is "-h" or "--help")) { o.WriteLine("Usage:\n" + Usage); return ExitCodes.Ok; }
        try
        {
            var a = CliArgs.Parse(args, 1, new HashSet<string> { "--data", "--settings", "--boot-dll" }, new HashSet<string> { "--repair", "--done" });
            if (a.Positional.Count > 0) throw new CliException(ExitCodes.Usage, $"unexpected '{string.Join(" ", a.Positional)}'");
            string data = a.Value("--data") ?? LauncherSettings.DefaultDirectory;
            string settingsFile = a.Value("--settings") ?? Path.Combine(data, "launcher.json");
            var settings = LauncherSettings.Load(settingsFile);
            string? dll = a.Value("--boot-dll")
                ?? HealthCheck.FindBootDll(settings, data, DataFiles.FindUp(Path.Combine("native", "AutoBoot", "prebuilt", "dscboot.dll")));
            var env = new SetupEnvironment { Settings = settings, DataDirectory = data, SettingsPath = settingsFile, BootDll = dll };
            var report = FirstRunSetup.Scan(env);
            if (a.Flag("--repair") && report.Repairs.Count > 0)
            {
                foreach (var line in FirstRunSetup.Repair(env, report)) o.WriteLine($"repaired: {line}");
                report = FirstRunSetup.Scan(env);
            }
            o.Write(FirstRunSetup.Format(report));
            if (a.Flag("--done")) FirstRunSetup.MarkDone(data, "dsc setup --done");
            return report.CanFinish ? ExitCodes.Ok : ExitCodes.Refused;
        }
        catch (CliException ex)
        {
            e.WriteLine($"dsc setup: {ex.Message}");
            return ex.ExitCode;
        }
    }
}
