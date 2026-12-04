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
        // Environment.WorkingSet, not Process.WorkingSet64: the latter lists every process on the machine (5-10 ms a line).
        $"\tws_mb={System.Environment.WorkingSet / 1048576}\tmanaged_mb={GC.GetTotalMemory(false) / 1048576}" +
        $"\tgc_pause_ms={GC.GetTotalPauseDuration().TotalMilliseconds:F0}\tgc2={GC.CollectionCount(2)}\ttp_pending={ThreadPool.PendingWorkItemCount}\ttp_threads={ThreadPool.ThreadCount}" +
        $"\tthread={(System.Environment.CurrentManagedThreadId == MainThreadId ? "main" : System.Environment.CurrentManagedThreadId.ToString(CultureInfo.InvariantCulture))}");

    static readonly int MainThreadId = System.Environment.CurrentManagedThreadId;

    /// <summary>
    /// Perf runs (DSC_PERF_CONTINUATIONS=1): every await continuation that resumes on the main thread is timed and noted
    /// with its async method when it took 3 ms or more. Call on the main thread once Godot's context is in place.
    /// </summary>
    public static void TimeContinuations()
    {
        if (!Enabled || System.Environment.GetEnvironmentVariable("DSC_PERF_CONTINUATIONS") != "1") return;
        if (SynchronizationContext.Current is { } inner and not TimedContext) SynchronizationContext.SetSynchronizationContext(new TimedContext(inner));
    }

    sealed class TimedContext(SynchronizationContext inner) : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => inner.Post(s =>
        {
            var sw = Stopwatch.StartNew();
            d(s);
            if (sw.Elapsed.TotalMilliseconds >= 3) Note($"continuation {Describe(d, s)}", sw.Elapsed.TotalMilliseconds);
        }, state);

        public override void Send(SendOrPostCallback d, object? state) => inner.Send(d, state);
        public override SynchronizationContext CreateCopy() => this;

        static string Describe(SendOrPostCallback d, object? state)
        {
            // An await's continuation: the state is the MoveNext delegate, whose target is the state machine's box.
            var target = (state as System.Delegate)?.Target ?? d.Target;
            var type = target?.GetType();
            if (type is { IsGenericType: true } && type.GetGenericArguments() is { Length: > 0 } args) type = args[^1];
            return type == null ? d.Method.Name : $"{type.DeclaringType?.Name}.{type.Name}";
        }
    }

    /// <summary>Marks the engine's first frames:the tree's process step and the renderer's draw (start and end).</summary>
    public static void HookFrames(SceneTree tree)
    {
        if (!Enabled) return;
        int processed = 0, pre = 0, post = 0;
        void OnProcess() { if (processed++ < 3) Mark($"frame {processed} process_frame"); if (processed == 2) { PerfSampler.Stop("frame 1 render end to frame 2"); PerfAllocations.Dump("first frame to frame 2"); } }
        void OnPre() { if (pre++ < 3) Mark($"frame {pre} render start"); }
        void OnPost() { if (post++ < 3) Mark($"frame {post} render end nodes={Performance.GetMonitor(Performance.Monitor.ObjectNodeCount)} objects={Performance.GetMonitor(Performance.Monitor.ObjectCount)}"); if (post == 1) PerfSampler.Start("frame2"); }
        int physics = 0;
        void OnPhysics() { if (physics++ < 5) Mark($"frame {physics} physics_frame"); }
        tree.PhysicsFrame += OnPhysics;
        tree.ProcessFrame += OnProcess;
        RenderingServer.FramePreDraw += OnPre;
        RenderingServer.FramePostDraw += OnPost;
    }

    /// <summary>The first physics steps: when the nodes' physics ran and when the deferred calls queued until then were done.</summary>
    public override void _PhysicsProcess(double delta)
    {
        if (_physics++ >= 5) return;
        int n = _physics;
        Mark($"frame {n} physics nodes");
        Callable.From(() => Mark($"frame {n} deferred queue drained")).CallDeferred();
    }

    int _physics;

    /// <summary>Times a piece of main-thread work and notes it when it took at least <paramref name="minMs"/>.</summary>
    public static void Timed(string what, System.Action work, double minMs = 0)
    {
        if (!Enabled) { work(); return; }
        var sw = Stopwatch.StartNew();
        work();
        if (sw.Elapsed.TotalMilliseconds >= minMs) Note(what, sw.Elapsed.TotalMilliseconds);
    }

    // ---- The launcher coming up over a game (DSC_PERF_OVERLAY=1): no tour, every open is timed and the report written. ----

    /// <summary>DSC_PERF_OVERLAY=1: time each time the launcher comes up over a game; the launcher keeps running.</summary>
    public static bool OverlayMode => Enabled && System.Environment.GetEnvironmentVariable("DSC_PERF_OVERLAY") == "1";
    static int _opens;
    static double _openAt = -1, _receivedAt = -1, _firstDrawAt, _lastDraw, _settledAt;
    static readonly List<(double At, double Dt)> OpenFrames = [];
    static bool _hooked;
    static int _processSeen, _preSeen;
    static double _preAt;
    const double OpenWindowMs = 3000;

    static double NowMs => Time.GetTicksUsec() / 1000.0;
    static long EpochMs => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>The pipe thread got the game's request (any thread).</summary>
    public static void OverlayReceived()
    {
        if (!OverlayMode) return;
        _receivedAt = NowMs;
        Note($"overlay: request received on the pipe thread epoch_ms={EpochMs}", 0);
    }

    /// <summary>The main thread starts bringing the launcher up over the game.</summary>
    public static void OverlayOpening(string how)
    {
        if (!OverlayMode) return;
        Hook();
        // Closed again before its window ended: its summary first.
        if (_openAt >= 0) Summarize("closed early");
        _opens++;
        _openAt = NowMs;
        _firstDrawAt = _settledAt = 0;
        _processSeen = _preSeen = 0;
        _lastDraw = _openAt;
        OpenFrames.Clear();
        double queued = _receivedAt >= 0 ? _openAt - _receivedAt : -1;
        _receivedAt = -1;
        PerfSampler.Start("overlay");
        Note($"overlay open #{_opens} ({how}) start epoch_ms={EpochMs} pipe_to_main_ms={queued:F1}", 0);
    }

    /// <summary>The pages' drop and fade finished.</summary>
    public static void OverlaySettled()
    {
        if (!OverlayMode || _openAt < 0 || _settledAt > 0) return;
        _settledAt = NowMs - _openAt;
        PerfSampler.Stop($"overlay open #{_opens} to settled");
        Note($"overlay open #{_opens} chrome settled", _settledAt);
    }

    static void Hook()
    {
        if (_hooked) return;
        _hooked = true;
        var tree = (SceneTree)Engine.GetMainLoop();
        var root = tree.Root.GetViewportRid();
        RenderingServer.ViewportSetMeasureRenderTime(root, true);
        // Where the time to the first frame goes: the process steps before it, and when its draw starts.
        tree.ProcessFrame += () =>
        {
            if (_openAt < 0 || _firstDrawAt > 0 || _processSeen++ >= 6) return;
            Note($"overlay open #{_opens} process frame {_processSeen} (process {Performance.GetMonitor(Performance.Monitor.TimeProcess) * 1000:F1} ms)", NowMs - _openAt);
        };
        RenderingServer.FramePreDraw += () =>
        {
            if (_openAt < 0 || _firstDrawAt > 0 || _preSeen++ >= 3) return;
            _preAt = NowMs;
            Note($"overlay open #{_opens} draw {_preSeen} starts", _preAt - _openAt);
        };
        RenderingServer.FramePostDraw += () =>
        {
            if (_openAt < 0) return;
            double now = NowMs;
            if (_firstDrawAt == 0)
            {
                _firstDrawAt = now - _openAt;
                PerfSampler.Stop($"overlay open #{_opens} to its first frame");
                var subs = tree.Root.FindChildren("*", nameof(SubViewport), true, false).OfType<SubViewport>()
                    .Where(s => s.RenderTargetUpdateMode != SubViewport.UpdateMode.Disabled && (s.GetParent() as CanvasItem)?.IsVisibleInTree() != false)
                    .Select(s => $"{s.GetParent()?.Name}/{s.Name}:{s.RenderTargetUpdateMode}:{s.Size.X}x{s.Size.Y}");
                Note($"overlay open #{_opens} first launcher frame drawn (draw took {now - _preAt:F1} ms, root gpu {RenderingServer.ViewportGetMeasuredRenderTimeGpu(root):F1} ms; views {string.Join(",", subs)})", _firstDrawAt);
            }
            OpenFrames.Add((now - _openAt, now - _lastDraw));
            _lastDraw = now;
            if (now - _openAt >= OpenWindowMs) Summarize("3 s");
        };
    }

    /// <summary>Back to the game: the open's summary now (the launcher stops drawing soon after).</summary>
    public static void OverlayClosing()
    {
        if (!OverlayMode) return;
        Note($"overlay open #{_opens} closing epoch_ms={EpochMs}", _openAt >= 0 ? NowMs - _openAt : 0);
        if (_openAt >= 0) Summarize("closed");
    }

    static void Summarize(string why)
    {
        // The open's summary: the first second frame by frame, then the whole window's frame times.
        var early = string.Join(" ", OpenFrames.Where(f => f.At < 1000).Select(f => string.Create(CultureInfo.InvariantCulture, $"{f.At:F0}:{f.Dt:F1}")));
        var dts = OpenFrames.Skip(1).Select(f => f.Dt).OrderBy(x => x).ToList();
        double p95 = dts.Count == 0 ? 0 : dts[Math.Min(dts.Count - 1, (int)(dts.Count * 0.95))];
        int over25 = dts.Count(d => d > 25), over50 = dts.Count(d => d > 50);
        lock (Report) Report.Append(CultureInfo.InvariantCulture,
            $"overlay\t#{_opens}\tfirst_draw_ms={_firstDrawAt:F1}\tsettled_ms={_settledAt:F1}\tframes={OpenFrames.Count}\tmean_ms={(dts.Count > 0 ? dts.Average() : 0):F2}" +
            $"\tp95_ms={p95:F1}\tmax_ms={(dts.Count > 0 ? dts[^1] : 0):F1}\tover25={over25}\tover50={over50}\tsummary_at={why}\tearly={early}\n");
        _openAt = -1;
        WriteReport();
    }

    /// <summary>Writes the report so far (the overlay mode never quits the launcher).</summary>
    public static void WriteReport()
    {
        if (!Enabled) return;
        string text;
        lock (Report) text = Report.ToString();
        try { System.IO.File.WriteAllText(LogPath!, text); } catch (System.IO.IOException ex) { GD.PushWarning($"Perf: {ex.Message}"); }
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
        if (OverlayMode)
        {
            // Only the opens are measured (OverlayOpening); the run ends when its driver says so.
            _done = true;
            return;
        }
        if (System.Environment.GetEnvironmentVariable("DSC_PERF_STEADY") == "1")
        {
            // Steady state: every page idle with the focus, then without it (the launcher's own background pacing),
            // then with the pointer moving over it; at the end Home minimised.
            _steady = new();
            double each = double.TryParse(System.Environment.GetEnvironmentVariable("DSC_PERF_EACH"), NumberStyles.Float, CultureInfo.InvariantCulture, out var e) ? e : 3;
            var only = System.Environment.GetEnvironmentVariable("DSC_PERF_PAGES") is { Length: > 0 } list ? list.Split(',') : null;
            foreach (var p in Pages)
            {
                if (p == "PvP" || only != null && !only.Contains(p)) continue;
                _steady.Enqueue((p, "settle", 1.5));
                _steady.Enqueue((p, "focused", each));
                _steady.Enqueue((p, "unfocused", each));
                _steady.Enqueue((p, "interacting", each));
            }
            _steady.Enqueue(("Home", "settle", 1.5));
            _steady.Enqueue(("Home", "focused", each));
            _steady.Enqueue(("Home", "minimised", each + 1));
            RenderingServer.FramePostDraw += OnSteadyDraw;
            _left = 6;
            return;
        }
        if (System.Environment.GetEnvironmentVariable("DSC_PERF_TOUR") == "1")
        {
            double each = double.TryParse(System.Environment.GetEnvironmentVariable("DSC_PERF_EACH"), NumberStyles.Float, CultureInfo.InvariantCulture, out var e) ? e : 4;
            _plan.Enqueue(("Home", 8));
            // DSC_PERF_TOUR_LOOPS=<n> (stress runs): the walk n times over, so memory or frame time that grows per visit shows.
            int loops = int.TryParse(System.Environment.GetEnvironmentVariable("DSC_PERF_TOUR_LOOPS"), out var l) ? Math.Clamp(l, 1, 100) : 1;
            for (int loop = 0; loop < loops; loop++)
                foreach (var p in Pages) if (p != "Home" && p != "PvP") _plan.Enqueue((p, each));
            _plan.Enqueue(("Home", 8));
        }
        else _plan.Enqueue(("Home", 10));
        _left = 6; // settle after start-up before the first sample
    }

    public override void _Process(double delta)
    {
        if (_done) return;
        if (_steady != null) { SteadyProcess(delta); return; }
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

    /// <summary>Set by the steady-state run: the window's focus as the launcher's pacing sees it (null: the real one).</summary>
    public static bool? FocusOverride;

    Queue<(string Page, string Phase, double Seconds)>? _steady;
    (string Page, string Phase)? _phase;
    int _ticks, _drawn;
    double _sGpu, _sRootGpu, _sMain, _sWall;
    long _sEpoch;
    TimeSpan _sCpu;
    double _lastRoot = -1;
    readonly Dictionary<ulong, double> _lastSub = [];
    readonly Dictionary<string, double> _subGpu = [], _subVisDraws = [], _subShadowDraws = [];
    readonly Dictionary<string, int> _subFrames = [];
    List<SubViewport>? _steadySubs;

    void OnSteadyDraw()
    {
        if (_phase == null || _phase.Value.Phase == "settle") return;
        _drawn++;
        _sMain += Performance.GetMonitor(Performance.Monitor.TimeProcess) * 1000;
        _draws += RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.TotalDrawCallsInFrame);
        // A view that did not draw keeps reporting its last time: count a time only when it changed (a fresh draw).
        double root = RenderingServer.ViewportGetMeasuredRenderTimeGpu(GetViewport().GetViewportRid());
        if (root != _lastRoot) { _sRootGpu += root; _sGpu += root; _lastRoot = root; }
        foreach (var s in _steadySubs ?? [])
        {
            if (!IsInstanceValid(s)) continue;
            var rid = s.GetViewportRid();
            double g = RenderingServer.ViewportGetMeasuredRenderTimeGpu(rid);
            if (_lastSub.TryGetValue(rid.Id, out var last) && g == last) continue;
            _lastSub[rid.Id] = g;
            if (g <= 0) continue;
            _sGpu += g;
            string key = $"{s.GetParent()?.GetParent()?.Name}/{s.GetParent()?.Name}";
            _subGpu[key] = _subGpu.GetValueOrDefault(key) + g;
            _subVisDraws[key] = _subVisDraws.GetValueOrDefault(key) + RenderingServer.ViewportGetRenderInfo(rid, RenderingServer.ViewportRenderInfoType.Visible, RenderingServer.ViewportRenderInfo.DrawCallsInFrame);
            _subShadowDraws[key] = _subShadowDraws.GetValueOrDefault(key) + RenderingServer.ViewportGetRenderInfo(rid, RenderingServer.ViewportRenderInfoType.Shadow, RenderingServer.ViewportRenderInfo.DrawCallsInFrame);
            _subFrames[key] = _subFrames.GetValueOrDefault(key) + 1;
        }
    }

    void SteadyProcess(double delta)
    {
        if (_frames++ == 0) Mark("first frame");
        _ticks++;
        if (_phase is { Phase: "interacting" })
        {
            // The pointer sweeping over the page: hovers, tooltips, highlights.
            var size = GetViewport().GetVisibleRect().Size;
            double t = Time.GetTicksMsec() / 1000.0;
            var pos = new Vector2((float)(0.5 + 0.42 * Math.Sin(t * 1.3)) * size.X, (float)(0.55 + 0.38 * Math.Sin(t * 2.1 + 1)) * size.Y);
            Input.ParseInputEvent(new InputEventMouseMotion { Position = pos, GlobalPosition = pos, Relative = pos - _lastPointer });
            _lastPointer = pos;
        }
        _left -= delta;
        if (_left > 0) return;
        if (_phase is { } done) EndPhase(done.Page, done.Phase);
        if (_steady!.Count == 0) { Finish(); return; }
        var (page, phase, seconds) = _steady.Dequeue();
        if (_phase?.Page != page) GoToPage?.Invoke(page);
        _phase = (page, phase);
        _left = seconds;
        if (phase == "unfocused" || phase == "minimised") SetFocus(false);
        if (phase == "minimised") DisplayServer.WindowSetMode(DisplayServer.WindowMode.Minimized);
        _steadySubs = GetTree().Root.FindChildren("*", nameof(SubViewport), true, false).OfType<SubViewport>().ToList();
        foreach (var s in _steadySubs) RenderingServer.ViewportSetMeasureRenderTime(s.GetViewportRid(), true);
        _ticks = _drawn = 0; _sGpu = _sRootGpu = _sMain = _draws = 0; _subGpu.Clear(); _subVisDraws.Clear(); _subShadowDraws.Clear(); _subFrames.Clear();
        _sCpu = Process.GetCurrentProcess().TotalProcessorTime;
        _sWall = Time.GetTicksUsec() / 1e6;
        _sEpoch = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        // DSC_PERF_SAMPLE=steady:<page>:<phase> samples the main thread through that phase (diagnostic, see PerfSampler).
        PerfSampler.Start($"steady:{page}:{phase}");
    }

    Vector2 _lastPointer;

    void SetFocus(bool focused)
    {
        FocusOverride = focused;
        GetTree().Root.PropagateNotification(focused ? (int)NotificationApplicationFocusIn : (int)NotificationApplicationFocusOut);
    }

    void EndPhase(string page, string phase)
    {
        PerfSampler.Stop($"steady {page} {phase}");
        if (phase == "focused" && System.Environment.GetEnvironmentVariable("DSC_PERF_PROCESSING") == "1")
        {
            // Which nodes run every frame on this page, and how many of them cannot be seen.
            var counts = new Dictionary<string, (int All, int Hidden)>();
            void Walk(Node n)
            {
                if (n.IsProcessing() || n.IsPhysicsProcessing() || n.IsProcessingInternal() || n.IsPhysicsProcessingInternal())
                {
                    bool hidden = n is CanvasItem ci ? !ci.IsVisibleInTree() : n is Node3D n3 && !n3.IsVisibleInTree();
                    string key = n.GetType().Name + (n.IsPhysicsProcessing() || n.IsPhysicsProcessingInternal() ? "(physics)" : "") + (n.IsProcessing() || n.IsPhysicsProcessing() ? "" : "(internal)");
                    var v = counts.GetValueOrDefault(key);
                    counts[key] = (v.All + 1, v.Hidden + (hidden ? 1 : 0));
                }
                foreach (var child in n.GetChildren()) Walk(child);
            }
            Walk(GetTree().Root);
            lock (Report) Report.Append(CultureInfo.InvariantCulture, $"processing\t{page}\t{string.Join(",", counts.OrderByDescending(p => p.Value.All).Select(p => $"{p.Key}={p.Value.All}/hidden {p.Value.Hidden}"))}\n");
        }
        if (phase == "unfocused") SetFocus(true);
        if (phase == "settle") return;
        double wall = Math.Max(Time.GetTicksUsec() / 1e6 - _sWall, 0.001);
        double cpu = (Process.GetCurrentProcess().TotalProcessorTime - _sCpu).TotalSeconds;
        int n = Math.Max(1, _drawn);
        string views = string.Join(",", _subGpu.OrderByDescending(p => p.Value).Select(p => string.Create(CultureInfo.InvariantCulture,
            $"{p.Key}={p.Value / wall:F0}[{p.Value / Math.Max(1, _subFrames[p.Key]):F2}ms/f;draws v{_subVisDraws[p.Key] / Math.Max(1, _subFrames[p.Key]):F0}/s{_subShadowDraws[p.Key] / Math.Max(1, _subFrames[p.Key]):F0}]")));
        lock (Report) Report.Append(CultureInfo.InvariantCulture,
            $"steady\t{page}\t{phase}\tstart_epoch_ms={_sEpoch}\tend_epoch_ms={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}" +
            $"\tfps={_drawn / wall:F1}\tticks_per_s={_ticks / wall:F0}\tgpu_ms_frame={_sGpu / n:F2}\tgpu_ms_s={_sGpu / wall:F0}\troot_gpu_ms_s={_sRootGpu / wall:F0}" +
            $"\tcpu_cores={cpu / wall:F3}\tmain_ms_frame={_sMain / n:F2}\tdraws={_draws / n:F0}\tmax_fps={Engine.MaxFps}\tlow_proc={OS.LowProcessorUsageMode}\tviews_gpu_ms_s={views}\n");
    }

    void Finish()
    {
        _done = true;
        Mark("tour done");
        if (System.Environment.GetEnvironmentVariable("DSC_PERF_GCINFO") == "1")
        {
            // The managed heap at the end: each generation's size and fragmentation, committed memory, pinned objects;
            // then the same after a full blocking, compacting collection (what is really alive).
            void Heap(string when)
            {
                var info = GC.GetGCMemoryInfo(GCKind.Any);
                var gens = string.Join(" ", info.GenerationInfo.ToArray().Select((g, i) => string.Create(CultureInfo.InvariantCulture,
                    $"{(i < 3 ? $"gen{i}" : i == 3 ? "loh" : "poh")}={g.SizeAfterBytes / 1048576.0:F0}MB(frag {g.FragmentationAfterBytes / 1048576.0:F0})")));
                Note(string.Create(CultureInfo.InvariantCulture,
                    $"gcinfo {when}: heap={info.HeapSizeBytes / 1048576.0:F0}MB committed={info.TotalCommittedBytes / 1048576.0:F0}MB frag={info.FragmentedBytes / 1048576.0:F0}MB pinned={info.PinnedObjectsCount} promoted={info.PromotedBytes / 1048576.0:F0}MB total_available={info.TotalAvailableMemoryBytes / 1073741824.0:F0}GB {gens} ws={System.Environment.WorkingSet / 1048576}MB"), 0);
            }
            Heap("end of tour");
            System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            Heap("after a full compacting collection");
        }
        if (System.Environment.GetEnvironmentVariable("DSC_PERF_SHOT") is { Length: > 0 } shot) GetViewport().GetTexture().GetImage().SavePng(shot);
        string text;
        lock (Report) text = Report.ToString();
        try { System.IO.File.WriteAllText(LogPath!, text); } catch (System.IO.IOException ex) { GD.PushWarning($"Perf: {ex.Message}"); }
        GetTree().Quit();
    }
}
