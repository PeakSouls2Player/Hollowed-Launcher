namespace DSCollection.Core.Games.Ds3;

/// <summary>
/// DS3 max FP from Attunement. DS3 keeps the max FP stored in the save and does not recompute it on load: batch test
/// 2026-11-03 (docs/research/ds3-casts.md) wrote ATN 99 onto a Warrior saved at ATN 6 and the game still had max FP 72,
/// the ATN 6 value. So the writer stores the value for the written Attunement.
/// Values: Fextralife's DS3 Attunement table (ATN 10-35 per point, 50, 60, 70, 80, 90, 99), plus ATN 6 = 72 (the
/// Warrior's saved max FP, OBSERVED); points between are interpolated linearly, below 6 extrapolated (INFERRED).
/// FP is a game-code curve, not a regulation row (CalcCorrectGraph holds only weapon scaling).
/// </summary>
public static class Ds3Fp
{
    static readonly (int Atn, int Fp)[] Points =
    [
        (6, 72), (10, 93), (11, 98), (12, 103), (13, 109), (14, 114), (15, 120), (16, 124), (17, 130), (18, 136), (19, 143),
        (20, 150), (21, 157), (22, 165), (23, 173), (24, 181), (25, 189), (26, 198), (27, 206), (28, 215), (29, 224),
        (30, 233), (31, 242), (32, 251), (33, 260), (34, 270), (35, 280), (50, 324), (60, 350), (70, 377), (80, 404),
        (90, 430), (99, 450),
    ];

    public static int MaxFp(int attunement)
    {
        int a = Math.Clamp(attunement, 1, 99);
        if (a <= Points[0].Atn)
            return Math.Max(0, (int)Math.Round(Points[0].Fp - (Points[0].Atn - a) * (Points[1].Fp - Points[0].Fp) / (double)(Points[1].Atn - Points[0].Atn)));
        for (int i = 1; i < Points.Length; i++)
            if (a <= Points[i].Atn)
            {
                var (a0, f0) = Points[i - 1];
                var (a1, f1) = Points[i];
                return (int)Math.Round(f0 + (f1 - f0) * (a - a0) / (double)(a1 - a0));
            }
        return Points[^1].Fp;
    }
}
