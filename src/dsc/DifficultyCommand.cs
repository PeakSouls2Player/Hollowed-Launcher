using DSCollection.Core.Difficulty;
using DSCollection.Core.Model;

namespace DSCollection.Cli;

/// <summary>
/// dsc difficulty: what the launcher's Difficulty step writes before a launch, from the command line (for checking a
/// preset in game without the launcher, and for putting the files back). Same writer and ledger as the launcher.
/// </summary>
public static class DifficultyCommand
{
    public const string Usage = """
          dsc difficulty <dsr|ds3> <off|tiered|scaled|hard> [--tier N] [--online] [--colour] [--install <dir>]

          --tier          the character's tier (1-10) for scaled and hard
          --online        as for an online launch: areas at their own tier, rows as shipped
          --colour        wrap the banner line in a <font color> tag (unverified in game)
          --install       the game's install folder (default: Steam's steamapps\common\<game>)
          off puts every value the launcher wrote back. Ledger: %LOCALAPPDATA%\DSCollection\difficulty
        """;

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length < 3) { error.WriteLine(Usage); return 1; }
        Game? game = args[1].ToLowerInvariant() switch { "dsr" => Game.Dsr, "ds3" => Game.Ds3, _ => null };
        DifficultyPreset? preset = args[2].ToLowerInvariant() switch
        {
            "off" => DifficultyPreset.Off, "tiered" => DifficultyPreset.Tiered, "scaled" => DifficultyPreset.Scaled, "hard" => DifficultyPreset.Hard, _ => null,
        };
        if (game is not Game g || preset is not DifficultyPreset p) { error.WriteLine(Usage); return 1; }
        int? tier = null;
        bool online = false, colour = false;
        string? install = null;
        for (int i = 3; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--tier": tier = int.Parse(args[++i]); break;
                case "--online": online = true; break;
                case "--colour" or "--color": colour = true; break;
                case "--install": install = args[++i]; break;
                default: error.WriteLine($"unknown option {args[i]}\n{Usage}"); return 1;
            }
        }
        install ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam", "steamapps", "common",
            g == Game.Dsr ? "DARK SOULS REMASTERED" : "DARK SOULS III");
        string? defs = FindUp(Path.Combine("data", "ref", "paramdefs"));
        var tiers = TierTable.Load();
        if (defs == null || tiers.Areas.Count == 0) { error.WriteLine("data/ref/paramdefs or data/difficulty not found next to dsc"); return 1; }
        var files = DifficultyFiles.ForInstall(g, install);
        if (files.GameParam == null) { error.WriteLine($"no game files to edit under {install} (DS3 needs Mod Engine's modengine.ini with an override folder)"); return 1; }
        var writer = new DifficultyWriter(DifficultyWriter.DefaultLedgerDirectory, tiers, defs) { ColourTags = colour };
        foreach (var line in writer.Apply(g, files, new DifficultyRequest(p, tier, online))) output.WriteLine(line);
        return 0;
    }

    static string? FindUp(string relative)
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
            for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
                if (Directory.Exists(Path.Combine(dir.FullName, relative))) return Path.Combine(dir.FullName, relative);
        return null;
    }
}
