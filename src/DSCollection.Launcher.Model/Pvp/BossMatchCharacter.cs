using System.Globalization;
using System.Text;

namespace DSCollection.Launcher.Model.Pvp;

/// <summary>
/// Boss Mode's part of the match loader's Character step: writes the boss ticket the boot DLL reads for this match
/// (which NpcParam row to possess, the arena HP and the damage scale). The ticket is per match and lives under the
/// arena session's own folder, never beside a playthrough's settings, so a boss can only ever appear in the arena.
/// The warp, the join and the spawn stay with the loader.
/// </summary>
public sealed class BossMatchCharacter(string sessionDir) : IMatchCharacter
{
    /// <summary>The ticket's file name inside the arena session folder.</summary>
    public const string TicketName = "boss-ticket.ini";

    public string TicketPath => Path.Combine(sessionDir, TicketName);

    public bool Handles(Loadout loadout) => loadout.IsBoss;

    public async Task PrepareAsync(MatchPlan plan, CancellationToken ct)
    {
        var boss = BossRoster.ById(plan.Loadout.BossId)
            ?? throw new InvalidOperationException($"Unknown boss '{plan.Loadout.BossId}'.");
        if (!plan.Rules.Mode.Bosses) throw new InvalidOperationException("Bosses fight only in Boss Mode.");
        Directory.CreateDirectory(sessionDir);
        await File.WriteAllTextAsync(TicketPath, Ticket(plan, boss), Encoding.ASCII, ct);
    }

    /// <summary>The ticket text: [boss] for the possessed boss; the boot DLL refuses a ticket whose match id is not the running match.</summary>
    public static string Ticket(MatchPlan plan, BossFighter boss)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.Append("; Boss Mode ticket (arena only). Written by the launcher for one match.\n");
        sb.Append("[boss]\n");
        sb.Append("match=").Append(plan.MatchId).Append('\n');
        sb.Append("game=").Append(BossRoster.GameKey(boss.Game)).Append('\n');
        sb.Append("boss=").Append(boss.BossId).Append('\n');
        sb.Append("npc_id=").Append(boss.NpcId.ToString(inv)).Append('\n');
        sb.Append("chr=").Append(boss.Chr).Append('\n');
        sb.Append("hp=").Append(BossRoster.ArenaHp.ToString(inv)).Append('\n');
        sb.Append("damage_scale=").Append(boss.DamageScale.ToString("0.000", inv)).Append('\n');
        sb.Append("team=").Append(plan.Team.ToString(inv)).Append('\n');
        sb.Append("spawn_entity=").Append(plan.Spawn.Entity.ToString(inv)).Append('\n');
        return sb.ToString();
    }
}
