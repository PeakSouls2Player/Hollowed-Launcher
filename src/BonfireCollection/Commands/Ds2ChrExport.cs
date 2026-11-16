using Lordran.Tools.Formats.Morpheme;
using SoulsFormats;

namespace BonfireCollection.Commands;

/// <summary>
/// ds2-chr-export cNNNN [--data DIR]: a DS2 character's animations (morpheme4\chr\cNNNN.anibnd.dcx: Morpheme NSA clips,
/// decoded with the EchoesOfLordran codec) as the neutral model, data\model\ds2-chr\cNNNN\anims\NAME.lanm, next to the
/// rig (skeleton.json, written by lr.cmd nmb-rig-dump --skeleton-json). LANM v1 (little-endian): "LANM", 1, float fps,
/// int frames, int channels; per frame: root trajectory pos (3 floats) + rot (4 floats, x y z w); per frame per channel:
/// local pos (3 floats) + rot (x y z w). Channel c drives rig bone AnimToRig[c] (skeleton.json). Space: Morpheme's
/// (Z up, forward -Y), converted to Havok's by BonfireHavok ds2-chr-havok.
/// Check: every clip decodes, channel count matches the rig's channel map.
/// </summary>
public static class Ds2ChrExport
{
    public static int Run(string[] args)
    {
        string chr = args[1], data = Ds2Collision.DefaultData;
        string anims = chr;   // --anims cNNNN: the animation set when the model uses another's (Benhart c7430 -> c7420)
        for (int i = 2; i < args.Length; i++) { if (args[i] == "--data") data = args[++i]; else if (args[i] == "--anims") anims = args[++i]; }
        string outDir = Path.Combine(Ds1Collision.ModelDir, "ds2-chr", chr);
        var skel = MorphemeSkeleton.Load(Path.Combine(outDir, "skeleton.json"));
        int channels = skel.AnimToRig?.Count ?? skel.Names.Count - 1;
        Directory.CreateDirectory(Path.Combine(outDir, "anims"));
        var bnd = BND4.Read(DCX.Decompress(File.ReadAllBytes(Path.Combine(data, "morpheme4", "chr", $"{anims}.anibnd.dcx"))));
        int ok = 0, bad = 0;
        foreach (var f in bnd.Files.Where(f => f.Name.EndsWith(".nsa", StringComparison.OrdinalIgnoreCase)))
        {
            string name = Path.GetFileNameWithoutExtension(f.Name);
            NsaAnim a;
            try { a = NsaCodec.Decode(NsaFile.Parse(f.Bytes)); }
            catch (Exception e) { Console.WriteLine($"  {name}: {e.Message}"); bad++; continue; }
            if (a.ChannelCount != channels) { Console.WriteLine($"  {name}: {a.ChannelCount} channels, rig map has {channels}"); bad++; continue; }
            using var w = new BinaryWriter(File.Create(Path.Combine(outDir, "anims", name + ".lanm")));
            w.Write("LANM".ToCharArray()); w.Write(1); w.Write((float)a.Fps); w.Write(a.Frames); w.Write(a.ChannelCount);
            for (int fr = 0; fr < a.Frames; fr++)
            {
                w.Write((float)a.RootPos[fr].X); w.Write((float)a.RootPos[fr].Y); w.Write((float)a.RootPos[fr].Z);
                var q = a.RootRot[fr]; w.Write((float)q.X); w.Write((float)q.Y); w.Write((float)q.Z); w.Write((float)q.W);
            }
            for (int fr = 0; fr < a.Frames; fr++)
                for (int c = 0; c < a.ChannelCount; c++)
                {
                    var p = a.Pos[c][fr]; var q = a.Rot[c][fr];
                    w.Write((float)p.X); w.Write((float)p.Y); w.Write((float)p.Z);
                    w.Write((float)q.X); w.Write((float)q.Y); w.Write((float)q.Z); w.Write((float)q.W);
                }
            ok++;
        }
        Console.WriteLine($"{chr}: {ok} DS2 clips exported, {bad} failed, rig {skel.Names.Count} bones / {channels} channels -> {outDir}\\anims");
        return ok > 0 ? 0 : 2;   // a few undecodable clips (Lenigrast: 1 of 122) don't stop the character
    }
}
