using System.Globalization;
using System.Numerics;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.Hubs;
using SoulsFormats;

namespace DSCollection.Launcher.Model.Models;

/// <summary>
/// One row of data/codex/seats.tsv (tools/NpcSeats): an NPC the game seats on a map object, the object's archive and its
/// placement relative to the NPC's root (FromSoftware space), and the sitting clip whose first frame
/// data/ref/poses/seats holds.
/// </summary>
public sealed record CodexSeat(Game Game, string Chr, int? CharaInit, string Map, string Model, string File, Vector3 Translation,
    Vector3 RotationDegrees, float Scale, string Clip)
{
    /// <summary>The seat's placement in the NPC's root space, Godot's axes (X mirrored, as <see cref="PartMesh"/> is).</summary>
    public Matrix4x4 Placement
    {
        get
        {
            const float rad = MathF.PI / 180f;
            var r = RotationDegrees * rad;
            // As the MSB places it: scale, then X, Z and Y turns, then the position.
            var fs = Matrix4x4.CreateScale(Scale) * Matrix4x4.CreateRotationX(r.X) * Matrix4x4.CreateRotationZ(r.Z)
                     * Matrix4x4.CreateRotationY(r.Y) * Matrix4x4.CreateTranslation(Translation);
            var flip = Matrix4x4.CreateScale(-1, 1, 1);
            return flip * fs * flip;
        }
    }
}

/// <summary>data/codex/seats.tsv: the NPCs the Codex stage seats, by game and chr (or CharaInit row for humans).</summary>
public sealed class CodexSeats
{
    readonly Dictionary<(Game, string), CodexSeat> _byChr = new();
    readonly Dictionary<(Game, int), CodexSeat> _byInit = new();

    public CodexSeats(string? tablePath)
    {
        if (tablePath == null || !File.Exists(tablePath)) return;
        foreach (var line in File.ReadLines(tablePath).Skip(1))
        {
            var f = line.Split('\t');
            if (f.Length < 15 || f[0].StartsWith('#')) continue;
            Game? game = f[0] switch { "dsr" => Game.Dsr, "ds2" => Game.Ds2, "ds3" => Game.Ds3, _ => null };
            if (game == null) continue;
            static float F(string s) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
            var seat = new CodexSeat(game.Value, f[1].Trim(), int.TryParse(f[2], out int init) ? init : null, f[4].Trim(), f[5].Trim(), f[6].Trim(),
                new Vector3(F(f[7]), F(f[8]), F(f[9])), new Vector3(F(f[10]), F(f[11]), F(f[12])), f[13].Trim() is { Length: > 0 } s ? F(s) : 1, f[14].Trim());
            if (seat.CharaInit is int i) _byInit.TryAdd((seat.Game, i), seat);
            else _byChr.TryAdd((seat.Game, seat.Chr), seat);
        }
    }

    public int Count => _byChr.Count + _byInit.Count;

    public IEnumerable<CodexSeat> All => _byChr.Values.Concat(_byInit.Values);

    /// <summary>The seat of a creature NPC (its chr), or null.</summary>
    public CodexSeat? ForChr(Game game, string chr) => _byChr.TryGetValue((game, chr), out var s) ? s : null;

    /// <summary>The seat of an armoured human (their CharaInitParam row), or null.</summary>
    public CodexSeat? ForHuman(Game game, int charaInit) => _byInit.TryGetValue((game, charaInit), out var s) ? s : null;

    /// <summary>
    /// The seat object's model, textured as the map draws it: DS3's object binders carry their textures; DSR's and DS2's
    /// take theirs from the map's texture archives (DSR map\mAA\*.tpfbhd, DS2 model\map\tAA_BB_00_00.tpfbhd).
    /// <paramref name="dataDirs"/>: the game's data folders (DS3 unpacked folders, DSR install, DS2 unpacked folders).
    /// Null when the files are missing.
    /// </summary>
    public static PartModel? LoadModel(CodexSeat seat, IEnumerable<string> dataDirs)
    {
        var dirs = dataDirs.ToList();
        string? file = dirs.Select(d => Path.Combine(d, seat.File.Replace('\\', Path.DirectorySeparatorChar))).FirstOrDefault(File.Exists);
        if (file == null) return null;
        try
        {
            // DS3 objects keep most textures in their map area's archives (map\m30\m30_*.tpfbhd), the object's own area
            // (o30xxxx: m30) as well as the map's.
            var headers = seat.Game switch
            {
                Game.Ds3 => new[] { seat.Map[..3], "m" + seat.Model.Substring(1, 2) }.Distinct()
                    .SelectMany(a => dirs.Select(d => Path.Combine(d, "map", a)).Where(Directory.Exists).SelectMany(d => Directory.GetFiles(d, $"{a}_*.tpfbhd"))),
                Game.Dsr => dirs.Select(d => Path.Combine(d, "map", seat.Map[..3])).Where(Directory.Exists).SelectMany(d => Directory.GetFiles(d, "*.tpfbhd")),
                _ => dirs.Select(d => Path.Combine(d, "model", "map", "t" + seat.Map[1..] + ".tpfbhd")).Where(File.Exists),
            };
            using var textures = new HubMaps.TextureArchive(headers.GroupBy(Path.GetFileName).Select(g => g.First()));
            var flv = PartModel.FlverOf(PartModel.ReadBinder(file)) ?? throw new InvalidDataException("no .flver");
            var wanted = FLVER2.Read(flv.Bytes).Materials.SelectMany(m => m.Textures)
                .Select(t => Path.GetFileNameWithoutExtension((t.Path ?? "").Replace('\\', '/')).ToLowerInvariant()).Where(n => n.Length > 0);
            return PartModel.ReadPartsbnd(file, textures.Get(wanted), rigidInModelSpace: true);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or EndOfStreamException or UnauthorizedAccessException or IndexOutOfRangeException)
        {
            return null;
        }
    }
}
