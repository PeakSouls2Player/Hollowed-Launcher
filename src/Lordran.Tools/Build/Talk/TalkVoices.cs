using SoulsFormats;

namespace Lordran.Tools.Build.Talk;

/// <summary>
/// DS1 NPC voices for translated talks (session 8, track npc; opt-in `build-pack --ds1-voices`, status U: needs an
/// in-game run). Formats, both FMOD Ex / FMOD Designer:
///  - DS1 (DSR sound\): per area a speech project frpg_sm{AA}.fev (FEV1, group "sm{AA}", category Voice) with one event
///    per line named "v%09d" of TalkParam.voiceId (Oscar 812000000 → event v812000000, Firelink 37000000 → v037000000),
///    whose sound definition /frpg_sm{AA}/v… plays wave bank/frpg_sm{AA}/v…/v….wav from frpg_sm{AA}.fsb (FSB4, MP3 mono
///    44.1 kHz; sm18 382 samples, 360 voice events);
///  - DS2: per map a speech bank sound/frpg2_sm{AA}{BB}.bnd (a stream placeholder .dm naming the project; the FSB5 Vorbis
///    frpg2_sm{AABB}.fsb loose in the game's sound folder) whose project in frpg2.fevbnd has one event per line named
///    "v%02d%02d%08d" (map AA, BB, NpcTalkParam.voiceId: decomp FUN_1404a5f20 builds it; Saulden 74100000 in m10_04 →
///    v100474100000, sound definition /frpg2_sm1004/v100474100000, wave bank/frpg2_sm1004/v7410/…); unvoiced lines use
///    voiceId 99999999 with a silent sample v{AABB}99999999 (119 vanilla rows).
/// Port: DS2 loads DS1's FEV1 projects and FSB4 banks (Atmosphere.SoundBanks, `--ds1-sound`, puts frpg_sm{AA}.fev into
/// frpg2.fevbnd, frpg2_sm{AABB}.bnd naming frpg_sm{AA}.dm, the FSB loose under title:/sound), so the only mismatch is
/// the event name. This renames DS1's voice events in a copy of the project: "v%09d" → "v{AABB}%08d" (NpcTalkParam keeps
/// DS1's voiceId). FEV1 stores names inline as u32 length (with NUL) + bytes; renaming shifts the bytes after it, and
/// the two header counts after the version (sm18: 18320 / 21376) are per-wave memory sizes (they differ by exactly
/// 8 × waves in sm18/sm11/sm12/m18/smain/xm10: 382, 23, 184, 58, 6, 1), not offsets or string sizes, so they stay.
/// Only exact length-prefixed names followed by a 16-byte GUID (FEV1 event header) are renamed; sound definition and
/// wave paths ("/frpg_sm18/v…", "bank/…") keep DS1's names.
/// Limits: one DS1 speech project serves one DS2 map (area 10's frpg_sm10 holds Firelink, the Burg and the Depths: a
/// second DS2 map from area 10 would need its own copy under another project name).
/// </summary>
public static class TalkVoices
{
    public static List<string> Build(Pack pack, string dsrRoot, string ds1Map, string ds2Map, IReadOnlyCollection<int> voiceIds)
    {
        var log = new List<string>();
        string area = ds1Map.Substring(1, 2), aabb = ds2Map.Substring(1, 2) + ds2Map.Substring(4, 2);
        string proj = $"frpg_sm{area}", snd = Path.Combine(dsrRoot, "sound");
        string fevPath = Path.Combine(snd, proj + ".fev"), fsbPath = Path.Combine(snd, proj + ".fsb");
        if (!File.Exists(fevPath) || !File.Exists(fsbPath)) { log.Add($"voices: no DS1 speech project {proj}"); return log; }

        var renames = voiceIds.Where(v => v > 0 && v != 99999999).Distinct()
            .ToDictionary(v => $"v{v:D9}", v => $"v{aabb}{v:D8}");
        // the fevbnd (shared with Atmosphere.SoundBanks, session 10: rename on top of its copy of the same project, which
        // carries the map sound rules SND3; before, this replaced it with DSR's original)
        byte[] fevBytes = pack.TryGetFile("gamedata", "sound/frpg2.fevbnd.dcx") ?? File.ReadAllBytes(Path.Combine(pack.Ds2Data, "sound", "frpg2.fevbnd.dcx"));
        var fevbnd = BND4.Read(DCX.Decompress(fevBytes, out DCX.CompressionInfo dcx));
        string name = $@"N:\FRPG2_64\SoundOutTemp\win64\{proj}\{proj}.fev";
        var existing = fevbnd.Files.FirstOrDefault(f => f.Name == name);
        byte[] src = existing?.Bytes ?? File.ReadAllBytes(fevPath);
        byte[] fev = Rename(src, renames, out var done);
        var missing = renames.Keys.Except(done).ToList();
        log.Add($"voices: {proj}.fev: {done.Count} of {renames.Count} voice events renamed v%09d → v{aabb}%08d ({fev.Length - src.Length:+0;-0} bytes){(existing != null ? " on the map sound copy" : "")}{(missing.Count > 0 ? $"; no event for {string.Join(", ", missing.Take(8))}" : "")}");
        if (existing != null) existing.Bytes = fev;
        else fevbnd.Files.Add(new BinderFile(fevbnd.Files[0].Flags, fevbnd.Files.Max(f => f.ID) + 1, name, fev));
        pack.AddFile("gamedata", "sound/frpg2.fevbnd.dcx", DCX.Compress(fevbnd.Write(), dcx));

        // the map's speech bank: TB's stream placeholder renamed to the DS1 project (as Atmosphere.SoundBanks does)
        byte[] smRaw = File.ReadAllBytes(Path.Combine(pack.Ds2Data, "sound", "frpg2_sm1002.bnd"));
        DCX.CompressionInfo? smInfo = null;
        if (DCX.Is(smRaw)) { smRaw = DCX.Decompress(smRaw, out DCX.CompressionInfo info); smInfo = info; }
        var smBnd = BND4.Read(smRaw);
        var dummy = smBnd.Files[0];
        smBnd.Files.Clear();
        smBnd.Files.Add(new BinderFile(dummy.Flags, dummy.ID, $@"N:\FRPG2_64\SoundOutTemp\win64\{proj}\{proj}.dm", dummy.Bytes));
        byte[] smOut = smBnd.Write();
        pack.AddFile("gamedata", $"sound/frpg2_sm{aabb}.bnd", smInfo != null ? DCX.Compress(smOut, smInfo) : smOut);
        pack.AddFile("title", $"sound/{proj}.fsb", File.ReadAllBytes(fsbPath));
        log.Add($"voices: frpg2_sm{aabb}.bnd → {proj}.dm, loose title/sound/{proj}.fsb ({new FileInfo(fsbPath).Length:N0} bytes)");
        return log;
    }

    /// <summary>Renames FEV1 event names (u32 length incl. NUL + ASCII + NUL, then a 16-byte GUID).</summary>
    public static byte[] Rename(byte[] fev, IReadOnlyDictionary<string, string> renames, out HashSet<string> done)
    {
        done = [];
        if (fev.Length < 4 || fev[0] != (byte)'F' || fev[1] != (byte)'E' || fev[2] != (byte)'V' || fev[3] != (byte)'1')
            throw new InvalidDataException("not an FMOD Designer FEV1 project");
        var o = new List<byte>(fev.Length + renames.Count * 8);
        int i = 0;
        while (i < fev.Length)
        {
            if (i + 4 <= fev.Length)
            {
                int len = BitConverter.ToInt32(fev, i);
                if (len is >= 2 and <= 64 && i + 4 + len + 16 <= fev.Length && fev[i + 4 + len - 1] == 0)
                {
                    string s = System.Text.Encoding.ASCII.GetString(fev, i + 4, len - 1);
                    if (s.Length > 0 && s[0] == 'v' && renames.TryGetValue(s, out var to) && s.All(ch => ch == 'v' || char.IsAsciiDigit(ch)))
                    {
                        var bytes = System.Text.Encoding.ASCII.GetBytes(to);
                        o.AddRange(BitConverter.GetBytes(bytes.Length + 1));
                        o.AddRange(bytes);
                        o.Add(0);
                        done.Add(s);
                        i += 4 + len;
                        continue;
                    }
                }
            }
            o.Add(fev[i++]);
        }
        return o.ToArray();
    }
}
