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
          dsc difficulty <dsr|ds2|ds3> <off|tiered|scaled|hard> [--tier N] [--online] [--colour]
          dsc difficulty ds2-extract <outDir> [list.txt]   copy files out of DS2's GameDataEbl (read only)

          --tier          the character's tier (1-10) for scaled and hard
          --online        as for an online launch: areas at their own tier, rows as shipped
          --colour        wrap the banner line in a <font color> tag (unverified in game)
          --inline        DS2: the tier on the same line as the area name (its popup draws one line)
          Edits the mod's source files the launcher mounts for a Collection session (DSR: GearPort's out\dsr, where the
          area-entry popups are redrawn with the tier line into menu\menu.drb.dcx and menu\ENGLISH\menu_local.tpf.dcx,
          DS3: the last me3 package with the file, Bonfire's ds3-build; DS2: the pack's title\enc_regulation.bnd.dcx and a
          gamedata\menu\text\english\mapname.fmg for the banner),
          never the game folder. off puts every value the launcher wrote back. DS2 keeps the pack's own file and the
          launcher puts it back after the game exits: run off when done with a DS2 check. Ledger: the launcher's data folder, difficulty\
        """;

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length >= 2 && args[1] == "ds2-extract") return Ds2ExtractCommand.Run(args, output, error);
        if (args.Length < 3) { error.WriteLine(Usage); return 1; }
        Game? game = args[1].ToLowerInvariant() switch { "dsr" => Game.Dsr, "ds2" => Game.Ds2, "ds3" => Game.Ds3, _ => null };
        DifficultyPreset? preset = args[2].ToLowerInvariant() switch
        {
            "off" => DifficultyPreset.Off, "tiered" => DifficultyPreset.Tiered, "scaled" => DifficultyPreset.Scaled, "hard" => DifficultyPreset.Hard, _ => null,
        };
        if (game is not Game g || preset is not DifficultyPreset p) { error.WriteLine(Usage); return 1; }
        int? tier = null;
        bool online = false, colour = false, inline = false;
        for (int i = 3; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--tier":
                    // A missing or non-numeric value is a usage error (polish audit: it was an unhandled exception).
                    if (i + 1 >= args.Length || !int.TryParse(args[++i], out int t))
                    { error.WriteLine($"dsc difficulty: --tier needs a number (1-10)\n{Usage}"); return 1; }
                    tier = t;
                    break;
                case "--online": online = true; break;
                case "--colour" or "--color": colour = true; break;
                case "--inline": inline = true; break;
                default: error.WriteLine($"unknown option {args[i]}\n{Usage}"); return 1;
            }
        }
        string? defs = FindUp(Path.Combine("data", "ref", "paramdefs"));
        var settings = DSCollection.Launcher.Model.LauncherSettings.Load();
        var files = DSCollection.Launcher.Model.Launch.DifficultyStep.FilesFrom(
            new DSCollection.Core.Launch.ModSources(settings.ModSourceRoots(), DSCollection.Launcher.Model.LauncherSettings.DefaultDirectory), g);
        if (g == Game.Ds2)
        {
            var enemies = Ds2EnemyTiers.Load();
            if (defs == null || enemies.Count == 0) { error.WriteLine("data/ref/paramdefs or data/difficulty/ds2-enemies.tsv not found next to dsc"); return 1; }
            output.WriteLine($"files: {files.GameParam}; {files.Msgbnd}");
            output.WriteLine(DSCollection.Launcher.Model.Launch.DifficultyStep.WithPictures(new Ds2DifficultyWriter(DifficultyWriter.DefaultLedgerDirectory, enemies, defs, TierTable.Load(), Ds2MapNames.Load()) { InlineBanner = inline }, settings)
                .Apply(files, new DifficultyRequest(p, tier, online)));
            return 0;
        }
        var tiers = TierTable.Load();
        if (defs == null || tiers.Areas.Count == 0) { error.WriteLine("data/ref/paramdefs or data/difficulty not found next to dsc"); return 1; }
        if (files.GameParam == null) { error.WriteLine($"no mod source files for {g} (see the launcher's mod sources)"); return 1; }
        output.WriteLine($"files: {files.GameParam}; {files.Msgbnd}{(files.MenuMsgbnd is { } m ? "; " + m : "")}");
        var writer = new DifficultyWriter(DifficultyWriter.DefaultLedgerDirectory, tiers, defs) { ColourTags = colour };
        var request = new DifficultyRequest(p, tier, online);
        foreach (var line in writer.Apply(g, files, request)) output.WriteLine(line);
        if (g == Game.Dsr)
            output.WriteLine(DSCollection.Launcher.Model.Launch.DifficultyStep.DsrBanner(settings.ExeDirOf(Game.Dsr),
                new DSCollection.Core.Launch.ModSources(settings.ModSourceRoots(), DSCollection.Launcher.Model.LauncherSettings.DefaultDirectory).Roots.DsrSource, request));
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
