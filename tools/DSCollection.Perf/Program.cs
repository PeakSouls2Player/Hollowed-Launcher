using System.Diagnostics;
using System.Text.Json;
using DSCollection.Core.Games.Ds2;
using DSCollection.Core.Games.Ds3;
using DSCollection.Core.Games.Dsr;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;

// Timing harness for docs/performance.md. No BenchmarkDotNet: Stopwatch, a first ("cold", in-process) call, warmup,
// then N measured runs; allocations per run from GC.GetAllocatedBytesForCurrentThread and, because opening a save now
// decrypts its entries on several threads, also GC.GetTotalAllocatedBytes(precise: true). Inputs are COPIES of data/saves
// in a temp folder; outputs go to that temp folder only.
//
//   dotnet run -c Release --project tools/DSCollection.Perf -- [--runs 20] [--warmup 3] [--json out.json] [--filter text]
//   dotnet run -c Release --project tools/DSCollection.Perf -- --dump out.txt   (behaviour record, see Equivalence.cs)

int runs = 20, warmup = 3;
string? jsonOut = null, filter = null, dumpOut = null;
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--runs": runs = int.Parse(args[++i]); break;
        case "--warmup": warmup = int.Parse(args[++i]); break;
        case "--json": jsonOut = args[++i]; break;
        case "--filter": filter = args[++i]; break;
        case "--dump": dumpOut = args[++i]; break;
        default: Console.Error.WriteLine($"unknown argument {args[i]}"); return 1;
    }
}

string? savesDir = ItemCatalog.FindUp("data/saves");
if (savesDir == null || !File.Exists(Path.Combine(savesDir, "DRAKS0005.sl2")))
{
    Console.Error.WriteLine("data/saves with Michael's saves not found above the current/app directory");
    return 2;
}
string work = Path.Combine(Path.GetTempPath(), $"dsc-perf-{Environment.ProcessId}");
string inDir = Path.Combine(work, "in"), outDir = Path.Combine(work, "out");
Directory.CreateDirectory(inDir);
Directory.CreateDirectory(outDir);
var saves = new (string Label, Game Game, string File, int TargetSlot)[]
{
    ("dsr", Game.Dsr, "DRAKS0005.sl2", 5),
    ("ds2", Game.Ds2, "DS2SOFS0000.sl2", 3),
    ("ds3", Game.Ds3, "DS30000.sl2", 2),
    ("ds3bc", Game.Ds3, "BonfireCollection.sl2", 2),
};
var path = new Dictionary<string, string>();
foreach (var s in saves)
{
    string dst = Path.Combine(inDir, s.File);
    File.Copy(Path.Combine(savesDir, s.File), dst, overwrite: true);
    path[s.Label] = dst;
}

if (dumpOut != null)
{
    Equivalence.Dump(dumpOut, saves, path, work);
    try { Directory.Delete(work, recursive: true); } catch (IOException) { }
    return 0;
}

var results = new List<Result>();
bool Want(string name) => filter == null || name.Contains(filter, StringComparison.OrdinalIgnoreCase);

void Bench(string name, Action action, Action? before = null)
{
    if (!Want(name)) return;
    var sw = new Stopwatch();
    before?.Invoke();
    long a0 = GC.GetAllocatedBytesForCurrentThread();
    sw.Start(); action(); sw.Stop();
    double cold = sw.Elapsed.TotalMilliseconds;
    long coldAlloc = GC.GetAllocatedBytesForCurrentThread() - a0;
    for (int w = 0; w < warmup; w++) { before?.Invoke(); action(); }
    GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
    var times = new double[runs];
    long alloc = 0, allocAll = 0;
    for (int r = 0; r < runs; r++)
    {
        before?.Invoke();
        long b = GC.GetAllocatedBytesForCurrentThread(), ball = GC.GetTotalAllocatedBytes(precise: true);
        sw.Restart(); action(); sw.Stop();
        alloc += GC.GetAllocatedBytesForCurrentThread() - b;
        allocAll += GC.GetTotalAllocatedBytes(precise: true) - ball;
        times[r] = sw.Elapsed.TotalMilliseconds;
    }
    Array.Sort(times);
    var res = new Result(name, cold, coldAlloc, times[runs / 2], times.Average(), times[0], times[^1], alloc / runs, allocAll / runs);
    results.Add(res);
    Console.WriteLine($"{name,-34} cold {cold,8:F2} ms  median {res.MedianMs,8:F3} ms  mean {res.MeanMs,8:F3}  min {res.MinMs,8:F3}  alloc/op thread {Mb(res.AllocPerOp),9}  process {Mb(res.AllocPerOpProcess),9}");
}

static string Mb(long bytes) => bytes >= 1 << 20 ? $"{bytes / 1048576.0:F2} MB" : $"{bytes / 1024.0:F1} KB";

// ---------------------------------------------------------------- name tables (row-name JSON loading)
Bench("names.load.dsr", () => GC.KeepAlive(new DsrItemNames()));
Bench("names.load.ds2", () => GC.KeepAlive(new Ds2ItemNames()));
Bench("names.load.ds3", () => GC.KeepAlive(new Ds3ItemNames()));
Bench("catalog.load", () => GC.KeepAlive(ItemCatalog.Load()));

var dsrNames = new DsrItemNames();
var ds2Names = new Ds2ItemNames();
var ds3Names = new Ds3ItemNames();
Bench("names.lookup.100k", () =>
{
    long n = 0;
    for (int i = 0; i < 25_000; i++)
    {
        n += dsrNames.Decode(DsrSaveLayout.TypeWeapon, 701000 + i % 16).Level;
        n += ds2Names.Get(1_000_000 + i % 5000 * 1000)?.Length ?? 0;
        n += ds3Names.Describe((uint)(2_010_000 + i % 10), false).Upgrade;
        n += ds3Names.Describe(0x40000000u | (uint)(i % 3000), false).Id;
    }
    GC.KeepAlive(n);
});

// ---------------------------------------------------------------- open + decrypt
Bench("open.dsr", () => GC.KeepAlive(DsrSaveFile.Open(path["dsr"])));
Bench("open.ds2", () => GC.KeepAlive(Ds2SaveFile.Open(path["ds2"])));
Bench("open.ds3", () => GC.KeepAlive(Ds3SaveFile.Open(path["ds3"])));
Bench("open.ds3bc", () => GC.KeepAlive(Ds3SaveFile.Open(path["ds3bc"])));

// ---------------------------------------------------------------- read every character (file already open, reader built once)
var dsrReader = new DsrSaveReader(dsrNames);
var ds2Reader = new Ds2SaveReader(ds2Names);
var ds3Reader = new Ds3SaveReader(ds3Names);
var dsrFile = DsrSaveFile.Open(path["dsr"]);
var ds2File = Ds2SaveFile.Open(path["ds2"]);
var ds3File = Ds3SaveFile.Open(path["ds3"]);
var ds3bcFile = Ds3SaveFile.Open(path["ds3bc"]);
Bench("read.slots.dsr", () => GC.KeepAlive(dsrReader.Read(dsrFile)));
Bench("read.slots.ds2", () => { for (int s = 1; s <= 10; s++) GC.KeepAlive(ds2Reader.ReadSlot(ds2File, s)); });
Bench("read.slots.ds3", () => { for (int s = 0; s < 10; s++) GC.KeepAlive(ds3Reader.ReadSlot(ds3File, s)); });
Bench("read.slots.ds3bc", () => { for (int s = 0; s < 10; s++) GC.KeepAlive(ds3Reader.ReadSlot(ds3bcFile, s)); });

// What the migrator and tests call: a new reader (its own name tables) + open + every slot.
foreach (var s in saves)
    Bench($"read.full.{s.Label}", () => GC.KeepAlive(MigrationSaves.Read(s.Game, path[s.Label])));
foreach (var s in saves)
    Bench($"startingclass.{s.Label}", () => GC.KeepAlive(MigrationSaves.StartingClass(s.Game, path[s.Label], s.TargetSlot)));

// ---------------------------------------------------------------- planning
var catalog = ItemCatalog.Load();
var m = new Migrator(catalog);
var chars = saves.ToDictionary(s => s.Label, s => MigrationSaves.Read(s.Game, path[s.Label]));
var cls = new Dictionary<(string, int), string?>();
foreach (var s in saves) foreach (var c in chars[s.Label]) cls[(s.Label, c.Slot)] = MigrationSaves.StartingClass(s.Game, path[s.Label], c.Slot);

(WritePlan Plan, MigrationReport Rep) PlanOne(string src, int slot, string tgt)
{
    var ss = saves.Single(x => x.Label == src);
    var ts = saves.Single(x => x.Label == tgt);
    var c = chars[src].Single(x => x.Slot == slot);
    var ch = m.Import(c, ss.Game, cls[(src, slot)]!);
    var existing = chars[tgt].Single(x => x.Slot == ts.TargetSlot);
    return m.Plan(ch, ts.Game, ts.TargetSlot, existing,
        new MigrationOptions { TargetClass = cls[(tgt, ts.TargetSlot)], MakeLastPlayed = true, AllowModItems = tgt != "ds3" });
}

Bench("plan.dsr4-to-ds3bc", () => GC.KeepAlive(PlanOne("dsr", 4, "ds3bc")));
Bench("plan.all-36", () =>
{
    int ok = 0;
    foreach (var s in saves)
        foreach (var c in chars[s.Label])
            foreach (var t in saves.Where(t => t.Game != s.Game))
            {
                try { if (PlanOne(s.Label, c.Slot, t.Label).Rep.Ok) ok++; }
                catch (MigrationRefusedException) { }
            }
    if (ok != 36) throw new InvalidOperationException($"{ok} plans ok, expected 36");
});

// ---------------------------------------------------------------- writing (input copy -> temp output, includes the writers' own verification)
void WriteBench(string name, string src, int slot, string tgt, ISaveWriter writer)
{
    var (plan, rep) = PlanOne(src, slot, tgt);
    if (!rep.Ok) throw new InvalidOperationException($"{name}: plan failed: {string.Join("; ", rep.Problems)}");
    string outPath = Path.Combine(outDir, name + ".sl2");
    Bench(name, () =>
    {
        var wr = writer.Write(path[tgt], outPath, plan);
        if (!wr.Ok) throw new InvalidOperationException($"{name}: {string.Join("; ", wr.Problems)}");
    }, before: () => { if (File.Exists(outPath)) File.Delete(outPath); });
}
WriteBench("write.ds3-1-to-dsr", "ds3", 1, "dsr", new DsrSaveWriter(dsrNames));
WriteBench("write.dsr4-to-ds2", "dsr", 4, "ds2", new Ds2SaveWriter(ds2Names));
WriteBench("write.dsr4-to-ds3", "dsr", 4, "ds3", new Ds3SaveWriter(ds3Names));
WriteBench("write.dsr4-to-ds3bc", "dsr", 4, "ds3bc", new Ds3SaveWriter(ds3Names));
// Writers as the e2e test builds them (default constructor: own name tables).
WriteBench("write.default-ctor.dsr4-to-ds3bc", "dsr", 4, "ds3bc", new Ds3SaveWriter());

if (jsonOut != null)
    File.WriteAllText(jsonOut, JsonSerializer.Serialize(new { runs, warmup, results }, new JsonSerializerOptions { WriteIndented = true }));
try { Directory.Delete(work, recursive: true); } catch (IOException) { }
return 0;

// AllocPerOp: GC.GetAllocatedBytesForCurrentThread (the calling thread only). AllocPerOpProcess: GC.GetTotalAllocatedBytes(precise),
// which also counts the worker threads the parallel decryption uses (and anything else the process allocated meanwhile).
sealed record Result(string Name, double ColdMs, long ColdAlloc, double MedianMs, double MeanMs, double MinMs, double MaxMs, long AllocPerOp, long AllocPerOpProcess);
