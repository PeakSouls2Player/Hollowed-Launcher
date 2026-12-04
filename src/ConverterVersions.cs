namespace GearPort;

/// <summary>run 19 (2026-11-13): --resume keeps a model file a previous run wrote, but only if that file was written after
/// the last change to the converter that makes it. A file from before (Ds2WeaponModel kept 12 DS2 weapons from before it
/// read DS3's SAT_Equip textures: 4x4 grey placeholders shipped for weeks) is rebuilt instead, with a warning. Bump a
/// converter's stamp below whenever a change alters its output. --keep-stale 1 keeps old files anyway (warning only).</summary>
public static class ConverterVersions
{
    // local time of the last output-changing edit of each converter
    public static readonly DateTime Ds2WeaponModel = new(2026, 12, 3, 6, 0, 0);   // DS3 chimes / talismans turned 180 about X onto DS2 chime templates (181 end to the 200 end) (was: 12-03 05:00 DS3 shields on greatshield templates stood up; 12-03 03:46 static meshes on their own node; DS3 shields turned (-y, x, z); 11-17 20:50 DS3 fists on DS2 fist templates in the fist frame; 11-17 17:55 DS3 staves turned head-up on DS2 staff templates; 11-13 mips (Dds.EnsureMips), own-name texture refs, SAT params, skinned meshes, FaceSet.Unk06 = palette count)
    public static readonly DateTime Ds2Armor = new(2026, 11, 16, 17, 40, 0);         // face bones to Head, SysTex holeblack interiors (was: 11-13 mips, other-gender TPF, same-role fallback, shared fills)
    public static readonly DateTime DsrWeaponModel = new(2026, 12, 3, 12, 0, 0);    // DS3 static meshes on their own node (Giant Door Shield off the hand) (was: 11-17 20:50 empty fist templates give way to Caestus WP_A_1000; 11-17 17:40 own texture names exactly NAME+role; 11-13 mips, WP_ texture refs renamed by role, bow/crossbow skin weights, skinned verts not re-transformed)
    public static readonly DateTime DsrArmor = new(2026, 11, 13, 20, 20, 0);         // mips, old-style g_* params, other-gender TPF, own-texture fallback, chainmail tiling
    public static readonly DateTime DsrFromDs2 = new(2026, 11, 13, 21, 5, 0);       // mips (shares DsrArmor.Core / DsrWeaponModel; its weapon parts also go by DsrWeaponModel's stamp), other-gender DS2 TPF, DS2 common skin
    // port-dsr-specials / -burst / -tags (src/MovesetsDsr/DsrSpecials.cs): --resume skips a step whose specials.done entry
    // carries an older stamp than these
    public static readonly DateTime DsrSpecials = new(2026, 12, 1, 21, 0, 0);       // clone all= / imports=, sp./atk. overrides: catalyst + template-weapon R2 bullets (was 12-01 18:00 run 19 specials as a GearPort command)
    public static readonly DateTime DsrBurst = new(2026, 12, 1, 18, 0, 0);          // run 19 Repeating Crossbow burst (was scratch probe dsrburst)
    public static readonly DateTime DsrTags = new(2026, 12, 1, 18, 0, 0);           // spell-parry description tags (was scratch probe dsrtag)
    public static readonly DateTime DsrFromDs2Weapons = new(2026, 11, 17, 20, 50, 0); // DS2 fists in the fist frame (was: 11-17 17:55 DS2 staves/chimes turned head-down on DSR catalyst templates; weapon parts only, armour keeps DsrFromDs2)

    static readonly object gate = new();
    static readonly List<string> stale = new();

    /// <summary>True if <paramref name="path"/> may be kept under --resume: it exists and was written after <paramref name="since"/>
    /// (or --keep-stale 1). A stale file is reported and false is returned, so the caller rebuilds it.</summary>
    public static bool Keep(string path, DateTime since)
    {
        if (!Program.Resume || !File.Exists(path)) return false;
        if (File.GetLastWriteTime(path) >= since) return true;
        bool keepStale = Program.Paths.GetValueOrDefault("keep-stale", "0") == "1";
        lock (gate)
        {
            stale.Add(path);
            if (stale.Count <= 20)
                Console.WriteLine($"  WARNING: {Path.GetFileName(path)} was written {File.GetLastWriteTime(path):yyyy-MM-dd HH:mm}, before its converter changed ({since:yyyy-MM-dd HH:mm}): {(keepStale ? "kept (--keep-stale)" : "rebuilding")}");
        }
        return keepStale;
    }

    /// <summary>One summary line at the end of a step (call from Program after the step ran).</summary>
    public static void Report()
    {
        lock (gate)
        {
            if (stale.Count == 0) return;
            Console.WriteLine($"WARNING: {stale.Count} resumed file(s) predated their converter's last change ({(Program.Paths.GetValueOrDefault("keep-stale", "0") == "1" ? "kept: --keep-stale" : "rebuilt")}); see ConverterVersions.cs");
            stale.Clear();
        }
    }
}
