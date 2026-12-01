using System.Globalization;
using SoulsFormats;
// msb <out.tsv> <msb file or dir>...: one row per treasure, enemy and entity part of every DSR (.msb) / DS3 (.msb.dcx) map.
// kind treasure: lots = the event's item lots (comma list), at its treasure part's position.
// kind enemy: npc = NpcParam row. kind part: any other part with an entity id (bonfires are found by entity id).
var inv = CultureInfo.InvariantCulture;
if (args.Length < 3 || args[0] != "msb") { Console.Error.WriteLine("usage: msb <out.tsv> <msb file or dir>..."); return 1; }
using var w = new StreamWriter(args[1]);
w.WriteLine("map\tkind\tname\tmodel\tentity\tnpc\tlots\tx\ty\tz");
string P(System.Numerics.Vector3 v) => string.Join('\t', new[] { v.X, v.Y, v.Z }.Select(f => f.ToString("0.##", inv)));
var files = args.Skip(2).SelectMany(a => Directory.Exists(a) ? Directory.GetFiles(a) : [a]).Where(f => f.Contains(".msb")).OrderBy(f => f);
foreach (var path in files)
{
  string map = Path.GetFileName(path).Split('.')[0];
  try { Dump(path, map); } catch (Exception ex) { Console.Error.WriteLine($"{map}: {ex.Message}"); }
}
return 0;

void Dump(string path, string map)
{
  if (path.EndsWith(".msb"))
  {
    var m = MSB1.Read(path);
    var parts = m.Parts.GetEntries().ToDictionary(p => p.Name, p => p);
    foreach (var e in m.Parts.Enemies) w.WriteLine($"{map}\tenemy\t{e.Name}\t{e.ModelName}\t{e.EntityID}\t{e.NPCParamID}\t\t{P(e.Position)}");
    foreach (var p in m.Parts.GetEntries()) if (p.EntityID > 0 && p is not MSB1.Part.Enemy) w.WriteLine($"{map}\tpart\t{p.Name}\t{p.ModelName}\t{p.EntityID}\t\t\t{P(p.Position)}");
    foreach (var t in m.Events.Treasures)
    {
      var at = t.TreasurePartName != null && parts.TryGetValue(t.TreasurePartName, out var tp) ? tp.Position : default;
      w.WriteLine($"{map}\ttreasure\t{t.Name}\t\t\t\t{string.Join(',', t.ItemLots.Where(l => l > 0))}\t{P(at)}");
    }
  }
  else
  {
    var m = MSB3.Read(path);
    var parts = m.Parts.GetEntries().ToDictionary(p => p.Name, p => p);
    foreach (var e in m.Parts.Enemies) w.WriteLine($"{map}\tenemy\t{e.Name}\t{e.ModelName}\t{e.EntityID}\t{e.NPCParamID}\t\t{P(e.Position)}");
    foreach (var p in m.Parts.GetEntries()) if (p.EntityID > 0 && p is not MSB3.Part.Enemy) w.WriteLine($"{map}\tpart\t{p.Name}\t{p.ModelName}\t{p.EntityID}\t\t\t{P(p.Position)}");
    foreach (var t in m.Events.Treasures)
    {
      var at = t.TreasurePartName != null && parts.TryGetValue(t.TreasurePartName, out var tp) ? tp.Position : default;
      w.WriteLine($"{map}\ttreasure\t{t.Name}\t\t\t\t{string.Join(',', new[] { t.ItemLot1, t.ItemLot2 }.Where(l => l > 0))}\t{P(at)}");
    }
  }
}
return 0;
