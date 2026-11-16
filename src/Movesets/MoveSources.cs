using Lordran.Tools.Build.Chr;
using Lordran.Tools.Formats.Havok;
using SoulsFormats;

namespace GearPort.Movesets;

/// <summary>Where a ported DS2 attack's animation comes from: DS3 (<see cref="Ds3AnimSource"/>) or DS1 Remastered
/// (<see cref="Ds1AsDs2Source"/>). Locals are in DS3 numbering (030000 = 1H R1 #1); clip ids are unique across sources.</summary>
public interface IMoveSource
{
    Ds1AnimBridge.Ds1Skeleton Skeleton { get; }
    string Game { get; }
    TAE? Tae(int n);
    Ds3AnimSource.Resolved? Resolve(int spAtk, int motion, int local);
    Ds1AnimBridge.Ds1Samples Samples(int clipId);
    /// <summary>Clip name tag in the NSA file name (Ds3aCCCLLLLLL / Ds1aTTTLLLLLL).</summary>
    string ClipTag(int clipId);
}

/// <summary>
/// 2026-11-09: DS1(R) weapons' own attacks for DS2 (Michael: every item from every game, own animations). DS1 TAE entries
/// and clips (<see cref="MovesetsDs3.Ds1MoveSource"/>) presented in the DS3 numbering the porter's slots use: DS3 kept DS1's
/// ids ×10 for the attacks it inherited (research ds3-target-movesets S3: 030000 ← 3000, 030320 ← 3300, 030900 ← 3900), the
/// table is <see cref="MovesetsDs3.Ds3MovesetsFromDs1.Slots"/>. DS1 has no backstep attack: the porter's fallback gives it
/// the rolling attack. DS1 event 1 (hit) and event 0 JumpTable ids are DS3's (S6), so hit and cancel windows read alike.
/// Clip ids: <see cref="ClipBase"/> + DS1 full id (TAE·10⁴ + local); TAE numbers <see cref="TaeBase"/> + DS1 TAE.
/// </summary>
public sealed class Ds1AsDs2Source(MovesetsDs3.Ds1MoveSource ds1) : IMoveSource
{
    public const int ClipBase = 800_000_000, TaeBase = 1000;
    public Ds1AnimBridge.Ds1Skeleton Skeleton => ds1.Skeleton;
    public string Game => "DS1";
    public TAE? Tae(int n) => null;   // weapon arts only (DS1 has none)

    public Ds3AnimSource.Resolved? Resolve(int spAtk, int motion, int local)
    {
        foreach (var (ds3, cands, _) in MovesetsDs3.Ds3MovesetsFromDs1.Slots)
        {
            if (ds3 != local) continue;
            foreach (int c in cands)
                if (ds1.Resolve(spAtk, motion, c) is { } r)
                    return new Ds3AnimSource.Resolved(local, TaeBase + r.Tae, r.Entry, ClipBase + r.ClipId, $"DS1 {c:D4}: {r.How}");
        }
        return null;
    }

    public Ds1AnimBridge.Ds1Samples Samples(int clipId) => ds1.Samples(clipId - ClipBase);
    public string ClipTag(int clipId) { int f = clipId - ClipBase; return $"Ds1a{f / 10000:D3}{f % 10000:D6}"; }
}
