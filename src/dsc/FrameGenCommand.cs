using System.Diagnostics;
using DSCollection.Core.Graphics;
using DSCollection.Core.Model;
using DSCollection.Core.Saves;

namespace DSCollection.Cli;

/// <summary>
/// dsc framegen: what the launcher's Frame generation step does to a game's NVIDIA driver profile, from the command line
/// (docs/framegen.md). on / off write directly (an elevated prompt is needed for the driver to take them); request goes
/// through the "DSCollection FrameGen" task like the launcher; install-task / uninstall-task are the one-time setup.
/// </summary>
public static class FrameGenCommand
{
    public const string Usage = """
          dsc framegen <status|on|off> [dsr|ds2|ds3]
          dsc framegen request <apply|restore> <dsr|ds2|ds3>
          dsc framegen dump <dsr|ds2|ds3> [hex-id...] | dump <all|every> [nvdrsdb0.bin]
          dsc framegen probe <dsr|ds2|ds3> <hex-id> <dword> | probe-delete <dsr|ds2|ds3> <hex-id>
          dsc framegen <sync|install-task|uninstall-task>

          status          the GPU, the task, and each game's driver profile and Smooth Motion values (all games when none is given)
          on              Smooth Motion on with DX11 allowed, the previous values kept in %LOCALAPPDATA%\DSCollection\framegen-restore.json
          off             the kept values back (a setting the profile did not have is deleted again); on and off need an elevated prompt
          request         the same through the FrameGen task, as the launcher does it (waits up to 5 s)
          dump            read-only: every setting the game's profile reads, and the driver's settings named like Smooth Motion
          probe           elevated: backs up the driver database to scratch\framegen\probe-backup, sets (probe-delete: deletes)
                          one setting on the game's profile, saves, and shows that id's raw records in the database
          sync            what the task runs: one request from %LOCALAPPDATA%\DSCollection\framegen-request.json
          install-task    one-time setup: copies dsc-framegen.exe to Program Files and registers the task (one UAC prompt)
          uninstall-task  removes the task and the copied helper (one UAC prompt)
        """;

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        string verb = args.Length > 1 ? args[1] : "";
        switch (verb)
        {
            case "sync":
                var result = FrameGenSync.Run();
                output.WriteLine(Describe(result));
                return result.Ok ? 0 : 1;
            case "probe" or "probe-delete":
                if (args.Length < (verb == "probe" ? 5 : 4) || GameNames.Parse(args[2]) is not Game pg) { error.WriteLine(Usage); return 1; }
                return Probe(pg, Convert.ToUInt32(args[3], 16), verb == "probe" ? Number(args[4]) : null, output, error);
            case "dump" when args.Length > 2 && args[2] is "all" or "every":
                return DumpAll(args.Length > 3 ? args[3] : null, args[2] == "every", output, error);
            case "dump":
                if (args.Length < 3 || GameNames.Parse(args[2]) is not Game dg) { error.WriteLine(Usage); return 1; }
                return Dump(dg, args.Skip(3).Select(a => Convert.ToUInt32(a, 16)).ToArray(), output, error);
            case "install-task": return InstallTask(output, error);
            case "uninstall-task": return Elevated(Path.Combine(Environment.SystemDirectory, "cmd.exe"), FrameGenTask.UninstallCommand(), output, error, "uninstall-task");
            case "request":
                if (args.Length < 4 || args[2] is not ("apply" or "restore") || GameNames.Parse(args[3]) is not Game rg) { error.WriteLine(Usage); return 1; }
                if (!FrameGen.IsTaskInstalled()) { error.WriteLine("the FrameGen task is not installed (dsc framegen install-task)"); return 2; }
                var r = FrameGenTask.Request(rg, args[2] == "apply");
                output.WriteLine(r == null ? "the FrameGen task did not answer within 5 s" : Describe(r));
                return r is { Ok: true } ? 0 : 1;
        }
        if (verb is not ("status" or "on" or "off")) { error.WriteLine(Usage); return 1; }
        Game[] games;
        if (args.Length > 2)
        {
            if (GameNames.Parse(args[2]) is not Game g) { error.WriteLine(Usage); return 1; }
            games = [g];
        }
        else if (verb == "status") games = FrameGen.Games;
        else { error.WriteLine(Usage); return 1; }

        if (verb == "status")
        {
            var gpus = NvDrs.GpuNames();
            output.WriteLine($"GPU: {(gpus.Count == 0 ? "no NVIDIA driver" : string.Join(", ", gpus))}; Smooth Motion supported: {FrameGen.IsSupported()}");
            output.WriteLine($"Task \"{FrameGenTask.TaskName}\": {(FrameGen.IsTaskInstalled() ? $"installed ({FrameGenTask.InstalledHelper})" : "not installed")}");
        }
        foreach (var game in games)
        {
            if (verb == "on") output.WriteLine($"{GameNames.Short(game)}: {FrameGen.ApplyForBoot(game, true).Message}");
            else if (verb == "off") output.WriteLine($"{GameNames.Short(game)}: {FrameGen.RestoreToken(game).Restore()}");
            if (!Status(game, output)) { error.WriteLine("no NVIDIA driver"); return 2; }
        }
        return 0;
    }

    static string Describe(FrameGenResult r) =>
        $"{(r.Ok ? "ok" : "failed")}: {r.Message}; profile {(r.Profile == null ? "none" : $"\"{r.Profile}\"")}; " +
        $"Enable {(r.Enable is uint e ? $"0x{e:X}" : "unset")}; APIs {(r.Apis is uint a ? $"0x{a:X}" : "unset")}";

    /// <summary>Finds the published helper (next to dsc, or out\dsc-framegen in the repo) and runs its elevated install.</summary>
    static int InstallTask(TextWriter output, TextWriter error)
    {
        string? helper = Path.Combine(AppContext.BaseDirectory, FrameGenTask.HelperExe);
        if (!File.Exists(helper)) helper = Program.FindUp(Path.Combine("out", "dsc-framegen", FrameGenTask.HelperExe));
        if (helper == null)
        {
            error.WriteLine($"{FrameGenTask.HelperExe} not found. Publish it first: dotnet publish src\\DSCollection.FrameGenHelper -c Release -o out\\dsc-framegen");
            return 2;
        }
        int code = Elevated(helper, "install", output, error, "install-task");
        if (code != 0) return code;
        bool ok = FrameGen.IsTaskInstalled();
        output.WriteLine(ok ? $"installed: task \"{FrameGenTask.TaskName}\" runs {FrameGenTask.InstalledHelper} sync" : "the install ran but the task is not there");
        return ok ? 0 : 1;
    }

    /// <summary>Runs <paramref name="exe"/> through a UAC prompt and waits for it.</summary>
    static int Elevated(string exe, string arguments, TextWriter output, TextWriter error, string what)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, arguments) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden })!;
            p.WaitForExit();
            if (p.ExitCode != 0) error.WriteLine($"{what} failed (exit code {p.ExitCode}; 3 = not elevated, 4 = schtasks refused)");
            else if (what == "uninstall-task") output.WriteLine($"removed task \"{FrameGenTask.TaskName}\" and {FrameGenTask.InstallDirectory}");
            return p.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            error.WriteLine($"{what}: the administrator prompt was declined or failed ({ex.Message})");
            return 5;
        }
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

    static readonly string[] SmoothMotionWords = ["smooth", "motion", "frame gen", "nvpresent"];

    /// <summary>Read-only: every setting the game's profile reads, then the driver's known settings whose name looks like
    /// Smooth Motion. Writes nothing to the driver.</summary>
    static int Dump(Game game, uint[] probe, TextWriter output, TextWriter error)
    {
        using var drs = NvDrs.Open();
        if (drs == null) { error.WriteLine("no NVIDIA driver"); return 2; }
        string exe = FrameGen.ExeOf(game);
        string? profile = drs.FindAppProfile(exe);
        output.WriteLine($"GPU: {string.Join(", ", NvDrs.GpuNames())}");
        output.WriteLine($"{exe}: profile {(profile == null ? "none" : $"\"{profile}\"")}");
        if (profile != null)
        {
            var settings = drs.EnumSettings(profile);
            if (settings == null) output.WriteLine($"  EnumSettings failed (NVAPI {drs.LastError})");
            else
            {
                output.WriteLine($"  {settings.Count} settings (location 0 this profile, 1 global, 2 base, 3 default; type 0 dword, 1 binary, 2 string, 3 wstring)");
                foreach (var s in settings.OrderBy(s => s.Id))
                    output.WriteLine($"  0x{s.Id:X8} type {s.Type} loc {s.Location} predef-current {(s.IsCurrentPredefined ? 1 : 0)} " +
                        $"current {s.Current} predefined {(s.IsPredefinedValid ? s.Predefined : "-")} name \"{s.Name}\"");
            }
            // EnumSettings leaves out some ids (Smooth Motion among them); GetSetting still reads them.
            foreach (var id in probe)
            {
                output.WriteLine($"  get 0x{id:X8}: {Show(drs.Get(profile, id))} name \"{NvDrs.SettingName(id)}\"");
                foreach (var line in RawRecords(id)) output.WriteLine($"  {line}");
            }
        }
        var ids = NvDrs.AvailableSettingIds();
        output.WriteLine($"driver knows {ids.Count} setting ids; names matching {string.Join(", ", SmoothMotionWords.Select(w => $"\"{w}\""))}:");
        foreach (var id in ids.OrderBy(i => i))
            if (NvDrs.SettingName(id) is { } name && SmoothMotionWords.Any(w => name.Contains(w, StringComparison.OrdinalIgnoreCase)))
                output.WriteLine($"  0x{id:X8} \"{name}\"");
        return 0;
    }

    /// <summary>Read-only: every profile's user-set settings (not the driver's predefined values), from the live store or
    /// from a saved nvdrsdb0.bin. One line per setting, sorted, so two dumps diff cleanly.</summary>
    static int DumpAll(string? file, bool every, TextWriter output, TextWriter error)
    {
        using var drs = file == null ? NvDrs.Open() : NvDrs.OpenFile(Path.GetFullPath(file));
        if (drs == null) { error.WriteLine(file == null ? "no NVIDIA driver" : $"NVAPI could not load {file}"); return 2; }
        var lines = new List<string>();
        foreach (var (profile, settings) in drs.EnumAllProfiles())
            foreach (var s in settings.Where(s => every || s.Location == 0 && !s.IsCurrentPredefined))
                lines.Add($"\"{profile}\" 0x{s.Id:X8} type {s.Type} loc {s.Location} predef-current {(s.IsCurrentPredefined ? 1 : 0)} current {s.Current} predefined {(s.IsPredefinedValid ? s.Predefined : "-")} name \"{s.Name}\"");
        lines.Sort(StringComparer.Ordinal);
        foreach (var l in lines) output.WriteLine(l);
        return 0;
    }

    const string DrsFolder = @"C:\ProgramData\NVIDIA Corporation\Drs";

    /// <summary>Writes (or with a null value deletes) one setting on the game's profile and saves, after copying the driver
    /// database to scratch\framegen\probe-backup. Then reads the raw database for that id, since NVAPI hides some ids
    /// from EnumSettings and GetSetting. Needs an elevated prompt; for finding the right Smooth Motion id.</summary>
    static int Probe(Game game, uint id, uint? value, TextWriter output, TextWriter error)
    {
        string? scratch = Program.FindUp(Path.Combine("scratch", "framegen"));
        if (scratch == null) { error.WriteLine(@"scratch\framegen not found (run from C:\Modding)"); return 2; }
        string backup = Path.Combine(scratch, "probe-backup", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(backup);
        foreach (var f in Directory.GetFiles(DrsFolder, "nvdrs*.bin")) File.Copy(f, Path.Combine(backup, Path.GetFileName(f)));
        output.WriteLine($"backed up {DrsFolder} to {backup}");

        using (var drs = NvDrs.Open())
        {
            if (drs == null) { error.WriteLine("no NVIDIA driver"); return 2; }
            string exe = FrameGen.ExeOf(game);
            if (drs.FindAppProfile(exe) is not { } profile) { error.WriteLine($"{exe}: no driver profile"); return 2; }
            bool done = value is uint v ? drs.Set(profile, id, v) : drs.Delete(profile, id);
            output.WriteLine($"{(value is uint w ? $"SetSetting 0x{id:X8}=0x{w:X}" : $"DeleteProfileSetting 0x{id:X8}")} on \"{profile}\": " +
                $"{(drs.LastError == 0 ? "ok" : $"NVAPI {drs.LastError}")}");
            if (drs.LastError == 0 || value == null)
            {
                bool saved = drs.Save();
                output.WriteLine($"SaveSettings: {(saved ? "ok" : $"NVAPI {drs.LastError}")}");
            }
        }
        foreach (var line in RawRecords(id)) output.WriteLine(line);
        return 0;
    }

    /// <summary>Every 16-byte setting record for <paramref name="id"/> in the current driver database (nvdrssel.bin picks
    /// nvdrsdb0 or 1): A4 00 10 00 | id | flags (0x1000 driver, 0x1002 user) | dword value. The profile is the name the
    /// pointer just before the record list points at.</summary>
    static IEnumerable<string> RawRecords(uint id)
    {
        int sel = File.ReadAllBytes(Path.Combine(DrsFolder, "nvdrssel.bin")) is [var s, ..] ? s : 0;
        string file = Path.Combine(DrsFolder, $"nvdrsdb{sel}.bin");
        byte[] db = File.ReadAllBytes(file);
        uint U(int at) => BitConverter.ToUInt32(db, at);
        int found = 0;
        for (int at = 0; at + 16 <= db.Length; at += 4)
        {
            if (U(at) != 0x001000A4 || U(at + 4) != id) continue;
            found++;
            int first = at;
            while (first >= 16 && U(first - 16) == 0x001000A4) first -= 16;
            uint namePtr = first >= 4 ? U(first - 4) : 0;
            string name = namePtr > 0 && namePtr < db.Length ? ReadUtf16(db, (int)namePtr) : "?";
            yield return $"raw {Path.GetFileName(file)} @0x{at:X}: id 0x{id:X8} flags 0x{U(at + 8):X} value 0x{U(at + 12):X} profile \"{name}\"";
        }
        if (found == 0) yield return $"raw {Path.GetFileName(file)}: no record for 0x{id:X8}";
    }

    static uint Number(string s) => s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? Convert.ToUInt32(s[2..], 16) : uint.Parse(s);

    static string ReadUtf16(byte[] db, int at)
    {
        int end = at;
        while (end + 1 < db.Length && (db[end] | db[end + 1]) != 0 && end - at < 512) end += 2;
        string s = System.Text.Encoding.Unicode.GetString(db, at, end - at);
        return s.Any(c => c > '˿' || char.IsControl(c)) ? "?" : s; // the pointer guess missed (another header layout)
    }

    static string Show(DrsValue? v) => v == null ? "unset" : $"0x{v.Value:X}{(v.UserSet ? "" : " (driver default)")}";
}
