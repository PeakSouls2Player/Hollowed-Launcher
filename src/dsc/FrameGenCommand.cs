using DSCollection.Core.Graphics;
using DSCollection.Core.Model;
using DSCollection.Core.Saves;

namespace DSCollection.Cli;

/// <summary>
/// dsc framegen: what the launcher's Frame generation step does to a game's NVIDIA driver profile, from the command line.
/// on records the profile's values and turns Smooth Motion on (as a boot would); off puts the recorded values back.
/// Both read the profile back afterwards. Same restore file as the launcher.
/// </summary>
public static class FrameGenCommand
{
    public const string Usage = """
          dsc framegen <status|on|off> [dsr|ds2|ds3]

          status          the GPU, and each game's driver profile and Smooth Motion values (all games when none is given)
          on              Smooth Motion on with DX11 allowed, the previous values kept in %LOCALAPPDATA%\DSCollection\framegen-restore.json
          off             the kept values back (a setting the profile did not have is deleted again)
        """;

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length < 2 || args[1] is not ("status" or "on" or "off")) { error.WriteLine(Usage); return 1; }
        Game[] games;
        if (args.Length > 2)
        {
            if (GameNames.Parse(args[2]) is not Game g) { error.WriteLine(Usage); return 1; }
            games = [g];
        }
        else if (args[1] == "status") games = [Game.Dsr, Game.Ds2, Game.Ds3];
        else { error.WriteLine(Usage); return 1; }

        if (args[1] == "status")
        {
            var gpus = NvDrs.GpuNames();
            output.WriteLine($"GPU: {(gpus.Count == 0 ? "no NVIDIA driver" : string.Join(", ", gpus))}; Smooth Motion supported: {FrameGen.IsSupported()}");
        }
        foreach (var game in games)
        {
            if (args[1] == "on") output.WriteLine($"{GameNames.Short(game)}: {FrameGen.ApplyForBoot(game, true).Message}");
            else if (args[1] == "off") output.WriteLine($"{GameNames.Short(game)}: {Restore(game)}");
            if (!Status(game, output)) { error.WriteLine("no NVIDIA driver"); return 2; }
        }
        return 0;
    }

    /// <summary>off for one game: the restore file's entries for its exe go back, others stay.</summary>
    static string Restore(Game game)
    {
        // A token for the exe restores exactly what ApplyForBoot recorded for it, the same as the launcher's post-exit step.
        var token = new FrameGen.Token(FrameGen.ExeOf(game), "", NvDrs.Open, FrameGen.DefaultRestorePath);
        return token.Restore();
    }

    static bool Status(Game game, TextWriter output)
    {
        using var drs = NvDrs.Open();
        if (drs == null) return false;
        string exe = FrameGen.ExeOf(game);
        string? profile = drs.FindAppProfile(exe);
        if (profile == null)
        {
            output.WriteLine($"  {exe}: no driver profile");
            return true;
        }
        output.WriteLine($"  {exe}: profile \"{profile}\"; Enable {Show(drs.Get(profile, FrameGen.SmoothMotionEnable))}; " +
            $"APIs {Show(drs.Get(profile, FrameGen.SmoothMotionApis))}");
        return true;
    }

    static string Show(DrsValue? v) => v == null ? "unset" : $"0x{v.Value:X}{(v.UserSet ? "" : " (driver default)")}";
}
