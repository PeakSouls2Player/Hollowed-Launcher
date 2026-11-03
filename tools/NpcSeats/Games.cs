using System.Numerics;
using SoulsFormats;

/// <summary>Each game's talking NPCs and map objects, read from its own map files.</summary>
static class Games
{
    /// <summary>DSR: map\MapStudio\*.msb; objects obj\oXXXX.objbnd.dcx; the MSB's InitAnimID is the starting clip.</summary>
    public static GameData Dsr(string install, Dictionary<string, string> names)
    {
        var npcs = new List<Npc>();
        foreach (var path in Directory.GetFiles(Path.Combine(install, "map", "MapStudio"), "m*.msb").Order())
        {
            string map = Path.GetFileNameWithoutExtension(path);
            if (map.StartsWith("m99")) continue;  // test maps
            MSB1 msb;
            try { msb = MSB1.Read(path); }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException) { continue; }
            var objs = msb.Parts.Objects.Select(o => new MapObject(o.ModelName, o.Position, o.Rotation, o.Scale,
                Path.Combine(install, "obj", o.ModelName + ".objbnd.dcx"), $"obj\\{o.ModelName}.objbnd.dcx")).ToList();
            // Map pieces too: a bench or a throne may be built into the map (mXXXXBXA10.flver.dcx).
            objs.AddRange(msb.Parts.MapPieces.Select(o => new MapObject(o.ModelName, o.Position, o.Rotation, o.Scale,
                Path.Combine(install, "map", map, $"{o.ModelName}A{map.Substring(1, 2)}.flver.dcx"), $"map\\{map}\\{o.ModelName}A{map.Substring(1, 2)}.flver.dcx", Piece: true)));
            foreach (var e in msb.Parts.Enemies.Where(e => e.TalkID > 0))
                npcs.Add(new Npc(map, e.Name, e.ModelName, e.EntityID, e.CharaInitID, e.Position, e.Rotation,
                    e.InitAnimID >= 0 ? [e.InitAnimID] : [], objs));
        }
        string chr = Path.Combine(install, "chr");
        return new GameData
        {
            Name = "dsr", Npcs = npcs, Names = names, ChrDirs = [chr],
            ClipName = id => id >= 0 ? $"a{id / 10000:00}_{id % 10000:0000}" : "a00_0000",
            HumanArchives = id => [$"c0000_a{id / 10000 % 10}{id % 10000 / 1000}x.anibnd.dcx", .. Directory.GetFiles(chr, "c0000_*.anibnd.dcx").Select(Path.GetFileName).OfType<string>()],
        };
    }

    /// <summary>
    /// DS3: map\mapstudio\*.msb.dcx; objects obj\oXXXXXX.objbnd.dcx; the starting clips are the looping
    /// ForceAnimationPlayback (2003[18]) calls on the NPC's entity in the map's and the common event scripts.
    /// </summary>
    public static GameData Ds3(string data, Dictionary<string, string> names)
    {
        var anims = Ds3Anims(Path.Combine(data, "event"));
        var npcs = new List<Npc>();
        foreach (var path in Directory.GetFiles(Path.Combine(data, "map", "mapstudio"), "m*.msb.dcx").Order())
        {
            string map = Path.GetFileName(path)[..12];
            MSB3 msb;
            try { msb = MSB3.Read(path); }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException) { continue; }
            var objs = msb.Parts.Objects.Select(o => new MapObject(o.ModelName, o.Position, o.Rotation, o.Scale,
                Path.Combine(data, "obj", o.ModelName + ".objbnd.dcx"), $"obj\\{o.ModelName}.objbnd.dcx")).ToList();
            // Map pieces too: Firelink's thrones are built into the map (map\m40_00_00_00\m40_00_00_00_XXXXXX.mapbnd.dcx).
            objs.AddRange(msb.Parts.MapPieces.Select(o => new MapObject(o.ModelName, o.Position, o.Rotation, o.Scale,
                Path.Combine(data, "map", map, $"{map}_{o.ModelName[1..]}.mapbnd.dcx"), $"map\\{map}\\{map}_{o.ModelName[1..]}.mapbnd.dcx", Piece: true)));
            foreach (var e in msb.Parts.Enemies.Where(e => e.TalkID > 0))
                npcs.Add(new Npc(map, e.Name, e.ModelName, e.EntityID, e.CharaInitID, e.Position, e.Rotation,
                    anims.TryGetValue(e.EntityID, out var a) ? a.Order().ToList() : [], objs));
        }
        string chr = Path.Combine(data, "chr");
        var dlc = Path.Combine(Path.GetDirectoryName(data.TrimEnd('\\', '/'))!, "ds3-dlc", "chr");
        return new GameData
        {
            Name = "ds3", Npcs = npcs, Names = names, ChrDirs = Directory.Exists(dlc) ? [chr, dlc] : [chr],
            ClipName = id => id >= 0 ? $"a000_{id:000000}" : "a000_0000",
            HumanArchives = id => [$"c0000_a{id / 10000 % 10}x.anibnd.dcx", "c0000_dlc1.anibnd.dcx", "c0000_dlc2.anibnd.dcx",
                "c0000_a00_hi.anibnd.dcx", .. Enumerable.Range(0, 10).Select(i => $"c0000_a{i}x.anibnd.dcx")],
        };
    }

    /// <summary>Entity → the clips the event scripts loop it in (ForceAnimationPlayback with loop set).</summary>
    static Dictionary<int, HashSet<int>> Ds3Anims(string eventDir)
    {
        var result = new Dictionary<int, HashSet<int>>();
        if (!Directory.Exists(eventDir)) return result;
        var common = Path.Combine(eventDir, "common_func.emevd.dcx");
        var commonEvents = File.Exists(common) ? EMEVD.Read(common).Events.GroupBy(e => e.ID).ToDictionary(g => g.Key, g => g.First()) : [];
        void Note(byte[] arg)
        {
            // Looping or not: a sitting idle may be held by the behaviour rather than the loop flag (Hawkwood's 90960).
            if (arg.Length < 12) return;
            int entity = BitConverter.ToInt32(arg, 0), anim = BitConverter.ToInt32(arg, 4);
            if (entity <= 0 || anim < 0) return;
            if (!result.TryGetValue(entity, out var set)) result[entity] = set = [];
            set.Add(anim);
        }
        void Scan(EMEVD.Event ev, byte[]? args)
        {
            for (int k = 0; k < ev.Instructions.Count; k++)
            {
                var ins = ev.Instructions[k];
                if (ins.Bank != 2003 || ins.ID != 18) continue;
                var arg = (byte[])ins.ArgData.Clone();
                if (args != null)
                {
                    foreach (var p in ev.Parameters.Where(p => p.InstructionIndex == k))
                        if (p.SourceStartByte + p.ByteCount <= args.Length && p.TargetStartByte + p.ByteCount <= arg.Length)
                            Array.Copy(args, p.SourceStartByte, arg, p.TargetStartByte, p.ByteCount);
                }
                // Without the caller's arguments a parameterised call names no one yet.
                else if (ev.Parameters.Any(p => p.InstructionIndex == k)) continue;
                Note(arg);
            }
        }
        foreach (var file in Directory.GetFiles(eventDir, "m*.emevd.dcx"))
        {
            EMEVD emevd;
            try { emevd = EMEVD.Read(file); }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException) { continue; }
            var events = emevd.Events.GroupBy(e => e.ID).ToDictionary(g => g.Key, g => g.First());
            foreach (var ev in emevd.Events)
            {
                Scan(ev, null);
                foreach (var ins in ev.Instructions)
                {
                    // 2000[0] RunEvent(slot, event, args...); 2000[6] RunCommonEvent(event, args...).
                    if (ins.Bank != 2000 || ins.ID is not (0 or 6)) continue;
                    int at = ins.ID == 0 ? 4 : 0;
                    if (ins.ArgData.Length < at + 4) continue;
                    long id = BitConverter.ToUInt32(ins.ArgData, at);
                    var args = ins.ArgData[(at + 4)..];
                    if (events.TryGetValue(id, out var target) || commonEvents.TryGetValue(id, out target)) Scan(target, args);
                }
            }
        }
        return result;
    }

    /// <summary>
    /// DS2 (SotFS, unpacked): NPCs are generators (param\generatorlocation_*, generatorregistparam_*), not MSB parts;
    /// objects are the MSB's (map\mXX\mXX.msb, model\obj\oXX_XXXX_XXXX.bnd). A generator's EnemyParam id gives its chr
    /// (its first four digits). DS2 has no starting clip in its data that this reads: the chr's idle is sampled.
    /// </summary>
    public static GameData Ds2(string data, Dictionary<string, string> names, HashSet<string>? only, string? work = null)
    {
        var npcs = new List<Npc>();
        string paramDir = Path.Combine(data, "param");
        foreach (var mapDir in Directory.GetDirectories(Path.Combine(data, "map"), "m*").Order())
        {
            string map = Path.GetFileName(mapDir);
            string msbPath = Path.Combine(mapDir, map + ".msb");
            string loc = Path.Combine(paramDir, $"generatorlocation_{map}.param"), reg = Path.Combine(paramDir, $"generatorregistparam_{map}.param");
            if (!File.Exists(msbPath) || !File.Exists(loc) || !File.Exists(reg)) continue;
            MSB2 msb;
            try { msb = MSB2.Read(msbPath); }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException) { continue; }
            var objs = msb.Parts.Objects.Select(o => new MapObject(o.ModelName, o.Position, o.Rotation, o.Scale,
                Path.Combine(data, "model", "obj", o.ModelName + ".bnd"), $"model\\obj\\{o.ModelName}.bnd")).ToList();
            var here = Ds2Params.Generators(loc, reg, Path.Combine(paramDir, $"generatorparam_{map}.param")).Where(g => only == null || only.Contains(g.Chr)).ToList();
            // Map pieces too, from the map's split archive (model\map\mXX.mapbhd/.mapbdt): copied out once into the work
            // folder, where the seat test reads them like any file. The table names the piece inside the archive.
            if (here.Count > 0 && work != null) objs.AddRange(Ds2Pieces(data, map, msb, work));
            foreach (var g in here)
                npcs.Add(new Npc(map, g.Name, g.Chr, g.Id, g.EnemyId, g.Pos, g.Rot, [], objs));
        }
        string model = Path.Combine(data, "model", "chr"), morpheme = Path.Combine(data, "morpheme4", "chr");
        return new GameData
        {
            Name = "ds2", Npcs = npcs, Names = names, ChrDirs = [model, morpheme],
            ClipName = _ => "idle",
        };
    }
    /// <summary>
    /// A DS2 map's pieces: each piece's FLVER copied out of model\map\mXX.mapbhd/.mapbdt to
    /// &lt;work&gt;\ds2\pieces\&lt;map&gt;\&lt;model&gt;.flver(.dcx), with its source named "model\map\mXX.mapbhd|&lt;model&gt;".
    /// </summary>
    static IEnumerable<MapObject> Ds2Pieces(string data, string map, MSB2 msb, string work)
    {
        string bhd = Path.Combine(data, "model", "map", map + ".mapbhd"), bdt = Path.ChangeExtension(bhd, ".mapbdt");
        if (!File.Exists(bhd) || !File.Exists(bdt)) yield break;
        string dir = Path.Combine(work, "ds2", "pieces", map);
        Directory.CreateDirectory(dir);
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using (var reader = new BXF4Reader(bhd, bdt))
            foreach (var f in reader.Files.Where(f => f.Name.Contains(".flv", StringComparison.OrdinalIgnoreCase)))
            {
                string model = Path.GetFileName(f.Name.Replace('\\', '/')).Split('.')[0];
                string dcx = Path.Combine(dir, model + ".flver.dcx"), plain = Path.Combine(dir, model + ".flver");
                if (!File.Exists(dcx) && !File.Exists(plain))
                {
                    var bytes = reader.ReadFile(f);
                    File.WriteAllBytes(DCX.Is(bytes) ? dcx : plain, bytes.ToArray());
                }
                files[model] = File.Exists(dcx) ? dcx : plain;
            }
        foreach (var p in msb.Parts.MapPieces)
            if (files.TryGetValue(p.ModelName, out var file))
                yield return new MapObject(p.ModelName, p.Position, p.Rotation, p.Scale, file, $"model\\map\\{map}.mapbhd|{p.ModelName}", Piece: true);
    }
}
