using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using DSCollection.Core.Model;
using DSCollection.Core.Saves;

namespace DSCollection.Cli;

public static class Program
{
    static readonly string Usage = $"""
        dsc - DSCollection save inspector, migrator and boot tester

        Usage:
          dsc show <save.sl2> [--slot N] [--json] [--game dsr|ds2|ds3] [--max-items N] [--no-warnings]
        {MigrateCommands.Usage}
        {CharacterCommands.Usage}
        {MasterCommand.Usage}

        {BootCommand.Usage}

        {WikiCommands.Usage}

        {MapCommand.Usage}

        {DifficultyCommand.Usage}

        {ModsCommand.Usage}
        {FrameGenCommand.Usage}
        {HealthCommand.Usage}
        {SetupCommand.Usage}
        {UpdateCommand.Usage}

        dsc show (read-only):

          --slot N        only the character in slot N (the slot number dsc prints; DS3 slots are 0-9, DSR/DS2 1-10)
          --json          machine-readable output (always the full inventory)
          --game G        skip auto-detection and open the file as dsr, ds2 or ds3
          --max-items N   print at most N items per inventory category (text output only)
          --no-warnings   leave out the per-character warnings (text output only)

        The game is detected by trying each game's save key (file name first: DRAKS0005 = DSR,
        DS2SOFS0000 = DS2 SotFS, DS30000 = DS3); a mod save with another name still works.
        """;

    public static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        // Packaged (e.g. run from Claude's app): new files under %LocalAppData% are redirected (docs/research/packaged-appdata.md).
        try { if (DSCollection.Core.Common.AppDataPaths.Warning is { } appDataWarning) Console.Error.WriteLine("warning: " + appDataWarning); }
        catch (InvalidOperationException) { }   // a test host without a safe DSC_DATA_DIR: the command that needs the folder says so
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            Console.WriteLine(Usage);
            return args.Length == 0 ? 1 : 0;
        }
        if (args[0] == "boot")
        {
            if (!OperatingSystem.IsWindows())
            {
                Console.Error.WriteLine("dsc boot runs on Windows only.");
                return 1;
            }
            return BootCommand.Run(args);
        }
        if (args[0] == "wiki")
        {
            try { return WikiCommands.RunAsync(args, Console.Out, Console.Error).GetAwaiter().GetResult(); }
            catch (ArgumentException e) { Console.Error.WriteLine(e.Message); return 1; }
        }
        if (args[0] == "lore") return WikiCommands.RunLore(args, Console.Out);
        if (args[0] == "map") return MapCommand.Run(args);
        if (args[0] == "mods")
            return ModsCommand.Run(args, Console.Out, Console.Error);
        if (args[0] == "difficulty")
            return DifficultyCommand.Run(args, Console.Out, Console.Error);
        if (args[0] == "update")
            return UpdateCommand.Run(args, Console.Out, Console.Error);
        if (args[0] == "health")
            return HealthCommand.Run(args, Console.Out, Console.Error);
        if (args[0] == "setup")
            return SetupCommand.Run(args, Console.Out, Console.Error);
        if (args[0] == "framegen")
            return FrameGenCommand.Run(args, Console.Out, Console.Error);
        if (args[0] is "import" or "write" or "migrate")
            return MigrateCommands.Run(args, Console.Out, Console.Error);
        if (args[0] == "character")
            return CharacterCommands.Run(args, Console.Out, Console.Error);
        if (args[0] == "master")
            return MasterCommand.Run(args, Console.Out, Console.Error);
        if (args[0] != "show")
        {
            Console.Error.WriteLine($"unknown command '{args[0]}'\n");
            Console.Error.WriteLine(Usage);
            return 1;
        }

        string? path = null;
        int? slot = null, maxItems = null;
        bool json = false, warnings = true;
        Game? forced = null;
        for (int i = 1; i < args.Length; i++)
        {
            string a = args[i];
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{a} needs a value");
            try
            {
                switch (a)
                {
                    case "--slot": slot = int.Parse(Next()); break;
                    case "--json": json = true; break;
                    case "--max-items": maxItems = int.Parse(Next()); break;
                    case "--no-warnings": warnings = false; break;
                    case "--game":
                        string gv = Next();
                        forced = GameNames.Parse(gv) ?? throw new ArgumentException($"unknown game '{gv.ToLowerInvariant()}' (use dsr, ds2 or ds3)");
                        break;
                    default:
                        if (a.StartsWith("--")) throw new ArgumentException($"unknown option {a}");
                        if (path != null) throw new ArgumentException($"more than one save given ('{path}', '{a}')");
                        path = a;
                        break;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or FormatException)
            {
                Console.Error.WriteLine($"dsc: {ex.Message}");
                return 1;
            }
        }
        if (path == null) { Console.Error.WriteLine("dsc show: no save file given\n\n" + Usage); return 1; }
        if (!File.Exists(path)) { Console.Error.WriteLine($"dsc: file not found: {path}"); return 2; }

        OpenedSave save;
        try { save = SaveFiles.Detect(path, forced); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"dsc: {ex.Message}");
            return 3;
        }

        var report = new ShowReportBuilder().Build(path, save, slot);
        if (json)
        {
            var opts = new JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                DefaultIgnoreCondition = JsonIgnoreCondition.Never,
            };
            Console.WriteLine(JsonSerializer.Serialize(report, opts));
        }
        else Console.Write(TextRenderer.Render(report, maxItems, warnings));
        return report.SlotErrors.Count > 0 && report.Characters.Count == 0 ? 4 : 0;
    }

    public static string GameArg(Game g) => GameNames.Arg(g);
    public static string GameLabel(Game g) => GameNames.Short(g);
    public static string GameName(Game g) => GameNames.Full(g);

    /// <summary>Finds a repo-relative file or folder next to dsc (copied at build) or above the current directory.</summary>
    public static string? FindUp(string relative)
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
            for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
            {
                string candidate = Path.Combine(dir.FullName, relative);
                if (File.Exists(candidate) || Directory.Exists(candidate)) return candidate;
            }
        return null;
    }
}
