using System.Text;

namespace DSCollection.Cli;

/// <summary>Plain-text rendering of a <see cref="ShowReport"/>.</summary>
public static class TextRenderer
{
    public static string Render(ShowReport r, int? maxItems, bool warnings)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"File:       {r.File}");
        sb.AppendLine($"Game:       {r.GameName}");
        sb.AppendLine($"Detected:   {r.Detection}");
        sb.AppendLine(r.ContainerProblems.Count == 0 ? "Container:  OK (every entry's MD5 and length prefix check out)" : $"Container:  {r.ContainerProblems.Count} problem(s)");
        foreach (var p in r.ContainerProblems) sb.AppendLine($"  ! {p}");
        sb.AppendLine($"Characters: {r.Characters.Count}   ({r.Note})");
        foreach (var e in r.SlotErrors) sb.AppendLine($"  ! could not read {e}");

        foreach (var c in r.Characters)
        {
            sb.AppendLine();
            string title = $"== Slot {c.Slot}" + (c.MenuPosition != c.Slot ? $" (load screen #{c.MenuPosition})" : "") + $": {(c.Name.Length > 0 ? c.Name : "(no name)")} ";
            sb.AppendLine(title + new string('=', Math.Max(4, 72 - title.Length)));
            sb.AppendLine($"Class       {c.StartingClass ?? "unknown"}" + (c.ClassSource != null ? $"   [{c.ClassSource}]" : ""));
            sb.Append($"Level       SL {c.SoulLevel}   Souls {c.Souls}");
            if (c.SoulMemory is long sm) sb.Append($"   Soul memory {sm}");
            sb.AppendLine();
            sb.AppendLine($"Deaths      {Opt(c.Deaths)}   Play time {c.PlayTime ?? "unknown"}   NG+ {Opt(c.NewGamePlus)}");
            sb.AppendLine($"Stats       {Stats(c.Stats)}");

            var l = c.Launcher;
            if (l.Points == null) sb.AppendLine($"Launcher    {l.Status}");
            else
            {
                sb.AppendLine($"Launcher    level {l.Level} (imported from the {l.Baseline} class row)");
                sb.AppendLine($"  points    {Stats(l.Points)}");
                foreach (var p in l.Previews)
                    sb.AppendLine($"  -> {p.Game,-3}  SL {p.SoulLevel,-3} {Stats(p.Stats)}   [{p.Baseline}{(p.SameAsSave ? ", same as the save" : "")}{(p.UnplacedPoints > 0 ? $", {p.UnplacedPoints} unplaced" : "")}]");
            }
            foreach (var n in l.Notes) sb.AppendLine($"  ~ {n}");

            sb.AppendLine("Equipped");
            if (c.Equipped.Count == 0) sb.AppendLine("  (nothing)");
            foreach (var e in c.Equipped)
                sb.AppendLine($"  {e.Slot,-8} {ItemText(e.Name, e.Id, e.Upgrade ?? 0, e.Infusion)}");

            int total = c.Inventory.Sum(g => g.Count);
            sb.AppendLine($"Inventory   {total} entries");
            foreach (var g in c.Inventory)
            {
                sb.AppendLine($"  {g.Category} ({g.Count})");
                int shown = maxItems is int m ? Math.Min(m, g.Items.Count) : g.Items.Count;
                foreach (var i in g.Items.Take(shown))
                    sb.AppendLine($"    {ItemText(i.Name, i.Id, i.Upgrade, i.Infusion)}{(i.Quantity != 1 ? $" x{i.Quantity}" : "")}");
                if (shown < g.Items.Count) sb.AppendLine($"    ... {g.Items.Count - shown} more");
            }

            var b = c.Bosses;
            sb.AppendLine($"Bosses      {b.Defeated.Count} defeated   ({b.Detectable} of {b.TableRows} bosses detectable)");
            foreach (var d in b.Defeated) sb.AppendLine($"  + {d.Name}{(d.Area != null ? $" ({d.Area}{(d.Dlc ? ", DLC" : "")})" : "")}");
            sb.AppendLine($"  ~ {b.Note}");

            if (warnings)
            {
                sb.AppendLine($"Warnings    {c.Warnings.Count}");
                foreach (var w in c.Warnings) sb.AppendLine($"  ! {w}");
            }
        }
        return sb.ToString();
    }

    static string Opt(int? v) => v?.ToString() ?? "unknown";

    static string Stats(IReadOnlyDictionary<string, int> s) => string.Join("  ", s.Select(kv => $"{kv.Key} {kv.Value}"));

    static string ItemText(string? name, int id, int upgrade, string? infusion)
    {
        var sb = new StringBuilder();
        if (infusion != null) sb.Append(infusion).Append(' ');
        sb.Append(name ?? $"<no name, id {id}>");
        if (upgrade > 0) sb.Append($" +{upgrade}");
        if (name != null) sb.Append($"  [{id}]");
        return sb.ToString();
    }
}
