namespace DSCollection.Core.Games.Ds3;

/// <summary>
/// DS3 base max HP from Vigor and max stamina from Endurance. Like FP (<see cref="Ds3Fp"/>), DS3 keeps the max HP and stamina
/// stored in the save: the MASTER test character (2026-11-09, in game) had Vigor and Endurance 99 written and still showed
/// 454 HP and 95 stamina, the Knight template's Vigor 12 and Endurance 11 values. So the writer stores the values for the
/// written stats.
/// Values: Fextralife's DS3 Vigor table (every level 10-99; Vigor 12 = 454 matches the in-game read) and Endurance table
/// (9-41, 45, 50; Endurance 11 = 95 matches the in-game read), Endurance 99 = 170 (TheGamer's soft-cap article). Points
/// between are interpolated linearly, below the tables extrapolated (INFERRED).
/// </summary>
public static class Ds3HpStamina
{
    static readonly int[] HpFrom10 =
    [
        403, 427, 454, 483, 515, 550, 594, 638, 681, 723, 764, 804, 842, 879, 914, 947, 977, 1000, 1019, 1038, 1056, 1074, 1092,
        1109, 1125, 1141, 1157, 1172, 1186, 1200, 1213, 1226, 1238, 1249, 1260, 1269, 1278, 1285, 1292, 1297, 1300, 1302, 1304,
        1307, 1309, 1312, 1314, 1316, 1319, 1321, 1323, 1326, 1328, 1330, 1333, 1335, 1337, 1340, 1342, 1344, 1346, 1348, 1351,
        1353, 1355, 1357, 1359, 1361, 1363, 1365, 1367, 1369, 1371, 1373, 1375, 1377, 1379, 1381, 1383, 1385, 1386, 1388, 1390,
        1391, 1393, 1395, 1396, 1397, 1399, 1400,
    ];

    static readonly (int End, int Stamina)[] StaminaPoints =
    [
        (9, 92), (10, 94), (11, 95), (12, 97), (13, 98), (14, 100), (15, 102), (16, 104), (17, 106), (18, 108), (19, 110),
        (20, 112), (21, 114), (22, 116), (23, 118), (24, 120), (25, 122), (26, 125), (27, 127), (28, 129), (29, 132), (30, 134),
        (31, 136), (32, 139), (33, 141), (34, 144), (35, 146), (36, 149), (37, 152), (38, 154), (39, 157), (40, 160), (41, 160),
        (45, 160), (50, 161), (99, 170),
    ];

    public static int MaxHp(int vigor)
    {
        int v = Math.Clamp(vigor, 1, 99);
        if (v >= 10) return HpFrom10[v - 10];
        // Below the table: the 10-11 step (24) per point, inferred.
        return HpFrom10[0] - (10 - v) * (HpFrom10[1] - HpFrom10[0]);
    }

    public static int MaxStamina(int endurance)
    {
        int e = Math.Clamp(endurance, 1, 99);
        var p = StaminaPoints;
        if (e <= p[0].End) return p[0].Stamina - (p[0].End - e) * (p[1].Stamina - p[0].Stamina);
        for (int i = 1; i < p.Length; i++)
            if (e <= p[i].End)
            {
                var (e0, s0) = p[i - 1];
                var (e1, s1) = p[i];
                return (int)Math.Round(s0 + (s1 - s0) * (e - e0) / (double)(e1 - e0));
            }
        return p[^1].Stamina;
    }
}
