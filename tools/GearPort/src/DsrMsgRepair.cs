using SoulsFormats;

namespace GearPort;

/// <summary>
/// repair-dsr-msg --stock ITEM_MSGBND: puts back the entries GearPort's spell steps wrote outside
/// <see cref="DsrMsg.SpellFmgs"/> before that rule existed (NPC names 18/119, hair names 12/117, ...): for every GearPort
/// spell id (Magic rows named "GearPort ...") in every other FMG, the stock text comes back, or the entry goes when
/// stock has none. Writes out\dsr\msg\ENGLISH\item.msgbnd.dcx (renamed in, see <see cref="AtomicFile"/>).
/// </summary>
public static class DsrMsgRepair
{
    public static int Run()
    {
        string paramPath = DsrWeapons.OutDsr("param", "GameParam", "GameParam.parambnd.dcx"), msgPath = DsrWeapons.OutDsr("msg", "ENGLISH", "item.msgbnd.dcx");
        var ids = GameParams.LoadDsr(paramPath, Program.Paths["smithbox"])["Magic"].Rows.Where(r => r.Name?.StartsWith("GearPort ") == true).Select(r => r.ID).ToHashSet();
        var stock = BND3.Read(Program.Paths["stock"]).Files.ToDictionary(f => f.ID, f => FMG.Read(f.Bytes));
        var bnd = BND3.Read(msgPath);
        int restored = 0, removed = 0;
        foreach (var f in bnd.Files.Where(f => !DsrMsg.SpellFmgs.Contains(f.ID)))
        {
            var fmg = FMG.Read(f.Bytes);
            stock.TryGetValue(f.ID, out var s);
            bool changed = false;
            foreach (var e in fmg.Entries.Where(e => ids.Contains(e.ID)).ToList())
            {
                string? old = s?.Entries.FirstOrDefault(x => x.ID == e.ID)?.Text;
                if (old == e.Text) continue;
                if (old != null) { e.Text = old; restored++; } else { fmg.Entries.Remove(e); removed++; }
                changed = true;
            }
            if (changed) f.Bytes = fmg.Write();
        }
        AtomicFile.Save(msgPath, t => bnd.Write(t));
        Console.WriteLine($"DSR text: {restored} entries put back from stock, {removed} stray entries removed ({ids.Count} GearPort spell ids) → {msgPath}");
        return 0;
    }
}
