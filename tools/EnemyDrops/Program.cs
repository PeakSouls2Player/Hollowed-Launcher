using System.Globalization;
using System.Security.Cryptography;
using SoulsFormats;
var inv = CultureInfo.InvariantCulture;
if (args[0] == "bhd") {
  // bhd <decrypted bhd> <bdt or sparse copy> <out dir> <path...>: list (no bdt) or extract the named files
  var h = BHD5.Read(File.ReadAllBytes(args[1]), BHD5.Game.DarkSouls3);
  ulong Hash(string p) { uint x = 0; foreach (char c in p.ToLowerInvariant().Replace('\\','/')) x = x * 37 + c; return x; }
  var files = h.Buckets.SelectMany(b => b).ToList();
  using FileStream bdt = File.Exists(args[2]) ? File.OpenRead(args[2]) : null;
  foreach (var p in args.Skip(4)) {
    var fh = files.FirstOrDefault(f => f.FileNameHash == Hash(p));
    if (fh == null) { Console.WriteLine($"{p}: none"); continue; }
    Console.WriteLine($"{p}\t{fh.FileOffset}\t{fh.PaddedFileSize}");
    if (bdt != null) { Directory.CreateDirectory(args[3]); File.WriteAllBytes(Path.Combine(args[3], Path.GetFileName(p)), fh.ReadFile(bdt)); }
  }
  return 0;
}
if (args[0] == "msb") {
  using var mw = new StreamWriter(args[2]); mw.WriteLine("map\tname\tmodel\tnpc\tthink\tentity\tcharainit");
  foreach (var path in Directory.GetFiles(args[1]).OrderBy(x => x)) {
    string map = Path.GetFileName(path).Split('.')[0];
    if (path.EndsWith(".msb")) { var m = MSB1.Read(path); foreach (var e in m.Parts.Enemies) mw.WriteLine($"{map}\t{e.Name}\t{e.ModelName}\t{e.NPCParamID}\t{e.ThinkParamID}\t{e.EntityID}\t{e.CharaInitID}"); }
    else { var m = MSB3.Read(path); foreach (var e in m.Parts.Enemies) mw.WriteLine($"{map}\t{e.Name}\t{e.ModelName}\t{e.NPCParamID}\t{e.ThinkParamID}\t{e.EntityID}\t{e.CharaInitID}"); }
  }
  return 0;
}
string game = args[0], src = args[1], defs = args[2], outDir = args[3];
string[] want = args[4].Split(',');
Directory.CreateDirectory(outDir);
IBinder bnd;
if (Directory.Exists(src)) { var b = new BND4(); foreach (var p in Directory.GetFiles(src)) b.Files.Add(new BinderFile(Binder.FileFlags.Flag1, b.Files.Count, Path.GetFileName(p), File.ReadAllBytes(p))); bnd = b; }
else bnd = game switch {
  "ds3" => SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(src),
  "ds2" => BND4.Read(Ds2Decrypt(File.ReadAllBytes(src))),
  _ => BND3.Read(src) };
var defsByType = new Dictionary<string, PARAMDEF>();
if (File.Exists(defs)) foreach (var f in BND3.Read(defs).Files) { var d = PARAMDEF.Read(f.Bytes); defsByType[d.ParamType] = d; }
else foreach (var p in Directory.GetFiles(defs, "*.xml")) { try { var d = PARAMDEF.XmlDeserialize(p); defsByType[d.ParamType] = d; } catch {} }
if (want[0]=="ls") { foreach (var f in bnd.Files) Console.WriteLine(f.Name); return 0; }
foreach (var f in bnd.Files) {
  string name = Path.GetFileNameWithoutExtension(f.Name.Replace('\\','/'));
  if (!want.Any(w => w == "*" ? true : w.EndsWith("*") ? name.StartsWith(w.TrimEnd('*'), StringComparison.OrdinalIgnoreCase) : name.Equals(w, StringComparison.OrdinalIgnoreCase))) continue;
  PARAM p; try { p = PARAM.Read(f.Bytes); } catch (Exception e) { Console.Error.WriteLine($"{name}: {e.Message}"); continue; }
  if (!defsByType.TryGetValue(p.ParamType, out var def)) { Console.Error.WriteLine($"{name}: no def {p.ParamType}"); continue; }
  bool ok=false; try { ok = p.ApplyParamdefCarefully(def); } catch {}
  if (!ok) { try { p.ApplyParamdef(def); } catch (Exception e) {
      if (name.StartsWith("generatorparam")) {
        var raw = f.Bytes; var fo = typeof(PARAM.Row).GetField("DataOffset", System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance);
        using var rw = new StreamWriter(Path.Combine(outDir, name + ".tsv")); rw.WriteLine("ID\tGeneratorRegistParam\titemId\titemId2ndOver");
        foreach (var r in p.Rows) { long o = (long)fo.GetValue(r); rw.WriteLine($"{r.ID}\t{BitConverter.ToInt32(raw,(int)o+8)}\t{BitConverter.ToUInt32(raw,(int)o+0x88)}\t{BitConverter.ToUInt32(raw,(int)o+0x8c)}"); }
        Console.WriteLine($"{name}: raw {p.Rows.Count} size {p.DetectedSize}"); continue; }
      if (name.StartsWith("generatorregistparam")) {
        var raw = f.Bytes; var fo = typeof(PARAM.Row).GetField("DataOffset", System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance);
        using var rw = new StreamWriter(Path.Combine(outDir, name + ".tsv")); rw.WriteLine("ID\tEnemyId");
        foreach (var r in p.Rows) { long o = (long)fo.GetValue(r); rw.WriteLine($"{r.ID}\t{BitConverter.ToInt32(raw,(int)o)}"); }
        continue; }
      Console.Error.WriteLine($"{name}: {e.Message}"); continue; } }
  var fields = p.AppliedParamdef.Fields.Where(x => x.DisplayType != PARAMDEF.DefType.dummy8).Select(x => x.InternalName).ToList();
  using var w = new StreamWriter(Path.Combine(outDir, name + ".tsv"));
  w.WriteLine(string.Join('\t', fields.Prepend("ID")));
  foreach (var r in p.Rows) w.WriteLine(string.Join('\t', fields.Select(x => Convert.ToString(r[x].Value, inv)).Prepend(r.ID.ToString(inv))));
  Console.WriteLine($"{name}: {p.Rows.Count}");
}
return 0;
static byte[] Ds2Decrypt(byte[] file) {
  var key = Convert.FromHexString("40178130DF0A94543309E171ECBF254C");
  var counter = new byte[16]; counter[0] = 0x80; file.AsSpan(0, 11).CopyTo(counter.AsSpan(1)); counter[15] = 1;
  using var aes = Aes.Create(); aes.Key = key;
  var data = file.AsSpan(32); var result = new byte[data.Length]; var ks = new byte[16];
  for (int o = 0; o < data.Length; o += 16) { aes.EncryptEcb(counter, ks, PaddingMode.None); int n = Math.Min(16, data.Length - o);
    for (int i = 0; i < n; i++) result[o + i] = (byte)(data[o + i] ^ ks[i]); for (int i = 15; i >= 12 && ++counter[i] == 0; i--) { } }
  return result;
}
