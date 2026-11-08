using System.Collections.Concurrent;
using System.Diagnostics.Tracing;
using System.Globalization;
using System.Runtime.InteropServices;

namespace DSCollection.Launcher.UI;

/// <summary>
/// Developer measurement (DSC_PERF_LOG with DSC_PERF_ALLOC=1): what the launcher allocates, by type and by thread (the
/// main thread or any other), from the runtime's allocation ticks (one every ~100 KB). <see cref="Dump"/> writes the
/// largest since the last dump to the perf report.
/// </summary>
sealed class PerfAllocations : EventListener
{
    static PerfAllocations? _on;
    static readonly ConcurrentDictionary<(bool Main, string Type), long> Bytes = new();
    static uint _mainOs;

    [DllImport("kernel32.dll")]
    static extern uint GetCurrentThreadId();

    /// <summary>Starts listening; call on the main thread.</summary>
    public static void Start()
    {
        if (_on != null || System.Environment.GetEnvironmentVariable("DSC_PERF_ALLOC") != "1" || !OperatingSystem.IsWindows()) return;
        _mainOs = GetCurrentThreadId();
        _on = new PerfAllocations();
    }

    protected override void OnEventSourceCreated(EventSource source)
    {
        if (source.Name == "Microsoft-Windows-DotNETRuntime") EnableEvents(source, EventLevel.Verbose, (EventKeywords)0x1);
    }

    protected override void OnEventWritten(EventWrittenEventArgs e)
    {
        if (e.EventName == null || !e.EventName.StartsWith("GCAllocationTick", StringComparison.Ordinal) || e.PayloadNames == null || e.Payload == null) return;
        int ti = e.PayloadNames.IndexOf("TypeName"), ai = e.PayloadNames.IndexOf("AllocationAmount64");
        string type = ti >= 0 ? e.Payload[ti] as string ?? "?" : "?";
        long amount = ai >= 0 ? Convert.ToInt64(e.Payload[ai], CultureInfo.InvariantCulture) : 100_000;
        Bytes.AddOrUpdate((e.OSThreadId == _mainOs, type), amount, (_, v) => v + amount);
    }

    /// <summary>Notes the <paramref name="top"/> largest allocators since the last dump, then starts counting again.</summary>
    public static void Dump(string phase, int top = 12)
    {
        if (_on == null) return;
        var snapshot = Bytes.ToArray();
        Bytes.Clear();
        double mainTotal = snapshot.Where(k => k.Key.Main).Sum(k => k.Value) / 1048576.0, otherTotal = snapshot.Where(k => !k.Key.Main).Sum(k => k.Value) / 1048576.0;
        PerfProbe.Note($"alloc {phase} TOTAL main={mainTotal:F0}MB other={otherTotal:F0}MB", 0);
        foreach (var (key, bytes) in snapshot.OrderByDescending(k => k.Value).Take(top))
            PerfProbe.Note($"alloc {phase} {(key.Main ? "main" : "other")} {bytes / 1048576.0:F0}MB {key.Type}", 0);
    }
}
