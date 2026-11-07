using System.Diagnostics;
using System.Globalization;
using System.Text;
using Godot;

namespace DSCollection.Launcher.UI;

/// <summary>
/// Developer measurement of the launcher's own cost, on only with DSC_PERF_LOG=&lt;file&gt;: how long start-up takes (marks
/// through LauncherRoot._Ready, the first frame), then optionally (DSC_PERF_TOUR=1) a walk over every page that records
/// frame time, draw calls, the GPU time of every 3D view and the process's CPU use on each, and an idle stretch on Home
/// at the end (so a page's leftover cost after it was left shows up). Writes one tab-separated report and quits.
/// </summary>
public partial class PerfProbe : Node
{
    static readonly string? LogPath = System.Environment.GetEnvironmentVariable("DSC_PERF_LOG") is { Length: > 0 } p ? p : null;
    public static bool Enabled => LogPath != null;
    /// <summary>DSC_PERF_PACING=off: the tour measures the full-rate cost even when its window is not focused.</summary>
    public static bool HoldFullRate => Enabled && System.Environment.GetEnvironmentVariable("DSC_PERF_PACING") == "off";
    static readonly StringBuilder Report = new();
    static readonly Stopwatch Clock = Stopwatch.StartNew();
    static double _last;

    /// <summary>A start-up mark: milliseconds since the engine started and since the previous mark.</summary>
    public static void Mark(string what)
    {
        if (!Enabled) return;
        double now = Time.GetTicksUsec() / 1000.0;
        lock (Report) Report.Append(CultureInfo.InvariantCulture, $"mark\t{what}\t{now:F1}\t{now - _last:F1}{Extra()}\n");
        _last = now;
    }

    /// <summary>A measured piece of work (milliseconds), from anywhere.</summary>
    public static void Note(string what, double ms)
    {
        if (!Enabled) return;
        lock (Report) Report.Append(CultureInfo.InvariantCulture, $"note\t{what}\t{Time.GetTicksUsec() / 1000.0:F1}\t{ms:F1}{Extra()}\n");
    }

    /// <summary>Memory, total GC pause so far, the thread pool's queue and threads, and which thread wrote the line.</summary>
    static string Extra() => string.Create(CultureInfo.InvariantCulture,
        $"\tws_mb={Process.GetCurrentProcess().WorkingSet64 / 1048576}\tmanaged_mb={GC.GetTotalMemory(false) / 1048576}" +
        $"\tgc_pause_ms={GC.GetTotalPauseDuration().TotalMilliseconds:F0}\tgc2={GC.CollectionCount(2)}\ttp_pending={ThreadPool.PendingWorkItemCount}\ttp_threads={ThreadPool.ThreadCount}" +
        $"\tthread={(System.Environment.CurrentManagedThreadId == MainThreadId ? "main" : System.Environment.CurrentManagedThreadId.ToString(CultureInfo.InvariantCulture))}");

    static readonly int MainThreadId = System.Environment.CurrentManagedThreadId;

    /// <summary>Marks the engine's first frames: the tree's process step and the renderer's draw (start and end).</summary>
    public static void HookFrames(SceneTree tree)
    {
        if (!Enabled) return;
        int processed = 0, pre = 0, post = 0;
        void OnProcess() { if (processed++ < 3) Mark($"frame {processed} process_frame"); }
        void OnPre() { if (pre++ < 3) Mark($"frame {pre} render start"); }
        void OnPost() { if (post++ < 3) Mark($"frame {post} render end"); }
        int physics = 0;
        void OnPhysics() { if (physics++ < 2) Mark($"frame {physics} physics_frame"); }
        tree.PhysicsFrame += OnPhysics;
        tree.ProcessFrame += OnProcess;
        RenderingServer.FramePreDraw += OnPre;
        RenderingServer.FramePostDraw += OnPost;
    }

    /// <summary>
    /// Diagnostic (DSC_PERF_SHAPE=1): forces each control's minimum size bottom-up (text shaped, containers measured) and
    /// notes every control whose own share took 3 ms or more, then the page's total.
    /// </summary>
    public static void Strip(Control page)
    {
        if (!Enabled || page.Visible || System.Environment.GetEnvironmentVariable("DSC_PERF_STRIP") is not { Length: > 0 } list) return;
        var classes = list.Split(',');
        int removed = 0;
        void Walk(Node node)
        {
            foreach (var child in node.GetChildren())
            {
                bool custom = child.GetType().Namespace?.StartsWith("DSCollection", StringComparison.Ordinal) == true;
                if (classes.Contains(child.GetClass()) || classes.Contains(child.GetType().Name) || (custom && classes.Contains("custom")))
                {
                    node.RemoveChild(child);
                    removed++;
                }
                else Walk(child);
            }
        }
        Walk(page);
        Note($"strip {page.GetType().Name}: {removed} nodes ({list})", 0);
    }

    /// <summary>Diagnostic (DSC_PERF_STRIP=ClassA,ClassB; "custom" = our own classes): takes those nodes out of a hidden page.</summary>
    public static void ProfileLayout(Control page)
    {
        if (!Enabled || System.Environment.GetEnvironmentVariable("DSC_PERF_SHAPE") != "1") return;
        var total = Stopwatch.StartNew();
        int count = 0;
        void Walk(Node node, string path)
        {
            foreach (var child in node.GetChildren()) Walk(child, path + "/" + child.GetType().Name);
            if (node is not Control c) return;
            count++;
            var sw = Stopwatch.StartNew();
            c.GetCombinedMinimumSize();
            if (sw.Elapsed.TotalMilliseconds >= 3)
            {
                string text = c switch { Label l => l.Text, RichTextLabel r => r.Text, Button b => b.Text, _ => "" };
                if (text.Length > 50) text = text[..50] + $"…({text.Length})";
                Note($"layout {page.GetType().Name} {path[Math.Max(0, path.Length - 90)..]} \"{text.ReplaceLineEndings(" ")}\"", sw.Elapsed.TotalMilliseconds);
            }
        }
        Walk(page, page.GetType().Name);
        Note($"layout {page.GetType().Name} TOTAL ({count} controls)", total.Elapsed.TotalMilliseconds);
        // Then each container's sort, top-down (sizes handed to the children, text re-wrapped at its width).
        page.Size = page.GetViewport().GetVisibleRect().Size with { Y = page.GetViewport().GetVisibleRect().Size.Y - 60 };
        var sorts = Stopwatch.StartNew();
        void Sort(Node node, string path)
        {
            if (node is Container box)
            {
                var sw = Stopwatch.StartNew();
                box.Notification((int)Container.NotificationSortChildren);
                if (sw.Elapsed.TotalMilliseconds >= 3) Note($"sort {page.GetType().Name} {path[Math.Max(0, path.Length - 90)..]}", sw.Elapsed.TotalMilliseconds);
            }
            foreach (var child in node.GetChildren()) Sort(child, path + "/" + child.GetType().Name);
        }
        Sort(page, page.GetType().Name);
        Note($"sort {page.GetType().Name} first pass at {page.Size}", sorts.Elapsed.TotalMilliseconds);
        Sort(page, page.GetType().Name + " (2nd)");
        Note($"sort {page.GetType().Name} TOTAL", sorts.Elapsed.TotalMilliseconds);
    }

    /// <summary>A callable for CallDeferred that,under the probe, notes its own run time when it took 2 ms or more.</summary>
    public static Callable Deferred(string where, System.Action work) =>
        Enabled ? Callable.From(() => Timed($"deferred {where}", work, 2)) : Callable.From(work);

    public static readonly List<Control> ProbedPages = [];

    static string ScaleState(Node any) =>
        $"scale={any.GetTree().Root.ContentScaleFactor:F3} win={any.GetTree().Root.Size} font_size={((Control)any.GetTree().Root.GetChild(any.GetTree().Root.GetChildCount() - 1) is Control c ? c.GetThemeDefaultFontSize() : -1)}";

    public override void _PhysicsProcess(double delta)
    {
        if (_physics++ >= 2) return;
        int n = _physics;
        Mark($"frame {n} physics nodes {ScaleState(this)}");
        if (n == 1 && System.Environment.GetEnvironmentVariable("DSC_PERF_SHAPE") == "1")
            foreach (var page in ProbedPages)
            {
                var sw = Stopwatch.StartNew();
                page.GetCombinedMinimumSize();
                foreach (var c in page.FindChildren("*", "Control", true, false).OfType<Control>()) c.GetCombinedMinimumSize();
                Note($"frame 1 min sizes again {page.GetType().Name}", sw.Elapsed.TotalMilliseconds);
            }
        Callable.From(() => Mark($"frame {n} deferred queue drained {ScaleState(this)}")).CallDeferred();
    }

    int _physics;

    /// <summary>Times a piece of main-thread work and notes it when it took at least <paramref name="minMs"/>.</summary>
    public static void Timed(string what,System.Action work, double minMs = 0)
    {
        if (!Enabled) { work(); return; }
        var sw = Stopwatch.StartNew();
        work();
        if (sw.Elapsed.TotalMilliseconds >= minMs) Note(what, sw.Elapsed.TotalMilliseconds);
    }

    public System.Action<string>? GoToPage;
    public string[] Pages = [];
    int _frames;
    double _tick;
    readonly List<double> _ft = [];
    double _gpu, _cpuMain, _draws, _views;
    TimeSpan _procCpu;
    double _wall;
    string? _current;
    readonly Queue<(string Page, double Seconds)> _plan = new();
    double _left;
    bool _done;

    public override void _Ready()
    {
        ProcessMode = ProcessModeEnum.Always;
        RenderingServer.ViewportSetMeasureRenderTime(GetViewport().GetViewportRid(), true);
        if (System.Environment.GetEnvironmentVariable("DSC_PERF_TOUR") == "1")
        {
            double each = double.TryParse(System.Environment.GetEnvironmentVariable("DSC_PERF_EACH"), NumberStyles.Float, CultureInfo.InvariantCulture, out var e) ? e : 4;
            _plan.Enqueue(("Home", 8));
            foreach (var p in Pages) if (p != "Home" && p != "PvP") _plan.Enqueue((p, each));
            _plan.Enqueue(("Home", 8));
        }
        else _plan.Enqueue(("Home", 10));
        _left = 6; // settle after start-up before the first sample
    }

    public override void _Process(double delta)
    {
        if (_done) return;
        if (_frames++ == 0) { Mark("first frame"); PerfSampler.Stop("_Ready end to first frame"); PerfAllocations.Dump("_Ready end to first frame"); }
        // Memory and pauses each second through the settle and the first page (where the working set grows).
        if (delta > 0.05) Note($"long frame on {_current ?? "start"}", delta * 1000);
        if (Time.GetTicksMsec() < 30000)
        {
            _tick += delta;
            if (_tick >= 1) { _tick = 0; Note($"tick frames={_frames}", delta * 1000); PerfAllocations.Dump($"second to {Time.GetTicksMsec() / 1000}s", 6); }
        }
        if (_current != null)
        {
            _ft.Add(delta * 1000);
            _gpu += SubViewportGpu() + RenderingServer.ViewportGetMeasuredRenderTimeGpu(GetViewport().GetViewportRid());
            _cpuMain += Performance.GetMonitor(Performance.Monitor.TimeProcess) * 1000;
            _draws += RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.TotalDrawCallsInFrame);
        }
        _left -= delta;
        if (_left > 0) return;
        if (_current != null) Flush();
        if (_plan.Count == 0) { Finish(); return; }
        var (page, seconds) = _plan.Dequeue();
        GoToPage?.Invoke(page);
        _current = page;
        _left = seconds;
        _ft.Clear(); _gpu = _cpuMain = _draws = 0;
        _procCpu = Process.GetCurrentProcess().TotalProcessorTime;
        _wall = Time.GetTicksUsec() / 1e6;
        _views = 0;
    }

    List<SubViewport>? _subs;
    double SubViewportGpu()
    {
        // Every 3D view in the tree, measured (the list is found again each page: views are made on demand).
        if (_subs == null)
        {
            _subs = GetTree().Root.FindChildren("*", nameof(SubViewport), true, false).OfType<SubViewport>().ToList();
            foreach (var s in _subs) RenderingServer.ViewportSetMeasureRenderTime(s.GetViewportRid(), true);
        }
        double sum = 0; int active = 0;
        foreach (var s in _subs)
        {
            if (!IsInstanceValid(s)) continue;
            double g = RenderingServer.ViewportGetMeasuredRenderTimeGpu(s.GetViewportRid());
            sum += g;
            if (s.RenderTargetUpdateMode != SubViewport.UpdateMode.Disabled && g > 0) active++;
        }
        _views = Math.Max(_views, active);
        return sum;
    }

    void Flush()
    {
        PerfAllocations.Dump($"page {_current}", 8);
        int n = Math.Max(1, _ft.Count);
        var sorted = _ft.OrderBy(x => x).ToList();
        double p95 = sorted.Count == 0 ? 0 : sorted[Math.Min(sorted.Count - 1, (int)(sorted.Count * 0.95))];
        double wall = Time.GetTicksUsec() / 1e6 - _wall;
        double cpu = (Process.GetCurrentProcess().TotalProcessorTime - _procCpu).TotalSeconds;
        var proc = Process.GetCurrentProcess();
        Report.Append(CultureInfo.InvariantCulture,
            $"page\t{_current}\tfps={_ft.Count / Math.Max(wall, 0.001):F0}\tframe_ms={_ft.Sum() / n:F2}\tp95_ms={p95:F2}\tmax_ms={(sorted.Count > 0 ? sorted[^1] : 0):F1}" +
            $"\tgpu_ms={_gpu / n:F2}\tmain_ms={_cpuMain / n:F2}\tdraws={_draws / n:F0}\t3d_views={_views}\tsubviewports={_subs?.Count ?? 0}" +
            $"\tproc_cpu_pct={100 * cpu / Math.Max(wall, 0.001) / System.Environment.ProcessorCount:F1}\tcpu_cores={cpu / Math.Max(wall, 0.001):F2}" +
            $"\tws_mb={proc.WorkingSet64 / 1048576.0:F0}\tvram_mb={Performance.GetMonitor(Performance.Monitor.RenderVideoMemUsed) / 1048576.0:F0}" +
            $"\tfocused={DisplayServer.WindowIsFocused()}\tmax_fps={Engine.MaxFps}\tobjects={Performance.GetMonitor(Performance.Monitor.ObjectCount):F0}\tnodes={Performance.GetMonitor(Performance.Monitor.ObjectNodeCount):F0}\n");
        _subs = null;
    }

    void Finish()
    {
        _done = true;
        Mark("tour done");
        if (System.Environment.GetEnvironmentVariable("DSC_PERF_SHOT") is { Length: > 0 } shot) GetViewport().GetTexture().GetImage().SavePng(shot);
        string text;
        lock (Report) text = Report.ToString();
        try { System.IO.File.WriteAllText(LogPath!, text); } catch (System.IO.IOException ex) { GD.PushWarning($"Perf: {ex.Message}"); }
        GetTree().Quit();
    }
}
