using System.Runtime.InteropServices;
using System.Text;

namespace DSCollection.Launcher.UI;

/// <summary>
/// Developer measurement (DSC_PERF_LOG with DSC_PERF_SAMPLE=1, Windows): samples the main thread's native stack every
/// few milliseconds from a helper thread and counts, per module, how often it is the innermost one (where the time goes)
/// and how often it is on the stack at all. Godot's own frames have no symbols, but the modules say enough: the engine,
/// the GPU driver (shader and pipeline compiles), the .NET runtime or JIT-compiled code (C#), the OS.
/// Diagnostic only, never in a tour: a GC that starts while the main thread is suspended can hang the launcher (the GC
/// waits on the suspended main thread, the sampler on the GC). DSC_PERF_SAMPLE=1: _Ready end to the first frame;
/// =frame2: the first frame's end to the second.
/// </summary>
static class PerfSampler
{
    static volatile bool _running;
    static Thread? _thread;
    static readonly Dictionary<string, int> Leaf = new(), Inclusive = new(), LeafChains = new();
    static int _samples;

    public static void Start(string window = "1")
    {
        if (!PerfProbe.Enabled || System.Environment.GetEnvironmentVariable("DSC_PERF_SAMPLE") != window || !OperatingSystem.IsWindows() || _running) return;
        IntPtr main = OpenThread(0x0002 | 0x0008 | 0x0040 | 0x0010, false, GetCurrentThreadId());
        if (main == IntPtr.Zero) return;
        _running = true;
        _thread = new Thread(() => Loop(main)) { IsBackground = true, Name = "perf sampler", Priority = ThreadPriority.Highest };
        _thread.Start();
    }

    /// <summary>Stops sampling and notes the counts (samples of ~5 ms).</summary>
    public static void Stop(string phase)
    {
        if (!_running) return;
        _running = false;
        _thread?.Join();
        PerfProbe.Note($"sample {phase}: {_samples} samples", 0);
        foreach (var (m, n) in Leaf.OrderByDescending(p => p.Value).Take(15)) PerfProbe.Note($"sample leaf {m} {100.0 * n / Math.Max(1, _samples):F0}%", n);
        foreach (var (m, n) in Inclusive.OrderByDescending(p => p.Value).Take(15)) PerfProbe.Note($"sample on-stack {m} {100.0 * n / Math.Max(1, _samples):F0}%", n);
        foreach (var (m, n) in LeafChains.OrderByDescending(p => p.Value).Take(30)) PerfProbe.Note($"sample chain {m}", n);
    }

    static void Loop(IntPtr main)
    {
        IntPtr process = GetCurrentProcess();
        SymInitialize(process, null, true);
        var ctxBuffer = Marshal.AllocHGlobal(1232 + 16);
        IntPtr ctx = (ctxBuffer + 15) & ~(IntPtr)15;
        var frames = new List<ulong>(32);
        FunctionTableAccess table = SymFunctionTableAccess64;
        GetModuleBase moduleBase = SymGetModuleBase64;
        while (_running)
        {
            Thread.Sleep(5);
            frames.Clear();
            if (SuspendThread(main) == uint.MaxValue) continue;
            try
            {
                for (int i = 0; i < 1232; i += 8) Marshal.WriteInt64(ctx, i, 0);
                Marshal.WriteInt32(ctx, 0x30, 0x10000B); // ContextFlags = CONTEXT_FULL (AMD64)
                if (!GetThreadContext(main, ctx)) continue;
                var frame = new STACKFRAME64 { Params = new ulong[4], Reserved = new ulong[3], KdHelp = new KDHELP64 { Reserved0 = new ulong[2] } };
                frame.AddrPC.Offset = (ulong)Marshal.ReadInt64(ctx, 0xF8); frame.AddrPC.Mode = 3;
                frame.AddrFrame.Offset = (ulong)Marshal.ReadInt64(ctx, 0xA0); frame.AddrFrame.Mode = 3;
                frame.AddrStack.Offset = (ulong)Marshal.ReadInt64(ctx, 0x98); frame.AddrStack.Mode = 3;
                for (int i = 0; i < 24; i++)
                {
                    if (!StackWalk64(0x8664, process, main, ref frame, ctx, IntPtr.Zero, table, moduleBase, IntPtr.Zero)) break;
                    if (frame.AddrPC.Offset == 0) break;
                    frames.Add(frame.AddrPC.Offset);
                }
            }
            finally { ResumeThread(main); }
            if (frames.Count == 0) continue;
            _samples++;
            var mods = frames.Select(ModuleOf).ToList();
            Bump(Leaf, mods[0]);
            foreach (var m in mods.Distinct()) Bump(Inclusive, m);
            // The innermost frames, one per module change, with symbols where the module has them.
            var chain = new StringBuilder(Describe(process, frames[0]));
            string last = mods[0];
            int shown = 0;
            for (int i = 1; i < mods.Count && shown < 5; i++)
                if (mods[i] != last) { chain.Append(" < ").Append(Describe(process, frames[i])); last = mods[i]; shown++; }
            Bump(LeafChains, chain.ToString());
        }
        Marshal.FreeHGlobal(ctxBuffer);
        GC.KeepAlive(table);
        GC.KeepAlive(moduleBase);
    }

    static void Bump(Dictionary<string, int> d, string key) => d[key] = d.GetValueOrDefault(key) + 1;

    static readonly Dictionary<ulong, string> Modules = new();

    static string ModuleOf(ulong address)
    {
        ulong basePtr = SymGetModuleBase64(GetCurrentProcess(), address);
        if (basePtr == 0) return "(no module: JIT code?)";
        if (Modules.TryGetValue(basePtr, out var name)) return name;
        var sb = new StringBuilder(260);
        GetModuleFileName((IntPtr)(long)basePtr, sb, 260);
        return Modules[basePtr] = Path.GetFileName(sb.ToString());
    }

    static string Describe(IntPtr process, ulong address)
    {
        string module = ModuleOf(address);
        int size = 88 + 512;
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            for (int i = 0; i < size; i += 4) Marshal.WriteInt32(buffer, i, 0);
            Marshal.WriteInt32(buffer, 0, 88);     // SizeOfStruct
            Marshal.WriteInt32(buffer, 80, 500);   // MaxNameLen
            if (SymFromAddr(process, address, out _, buffer)) return $"{module}!{Marshal.PtrToStringAnsi(buffer + 84)}";
        }
        finally { Marshal.FreeHGlobal(buffer); }
        ulong basePtr = SymGetModuleBase64(process, address);
        return basePtr == 0 ? module : $"{module}+0x{(address - basePtr) >> 12:X}000";
    }

    [StructLayout(LayoutKind.Sequential)] struct ADDRESS64 { public ulong Offset; public ushort Segment; public uint Mode; }
    [StructLayout(LayoutKind.Sequential)]
    struct STACKFRAME64
    {
        public ADDRESS64 AddrPC, AddrReturn, AddrFrame, AddrStack, AddrBStore;
        public IntPtr FuncTableEntry;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public ulong[] Params;
        public int Far, Virtual;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)] public ulong[] Reserved;
        public KDHELP64 KdHelp;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct KDHELP64
    {
        public ulong Thread; public uint ThCallbackStack, ThCallbackBStore, NextCallback, FramePointer;
        public ulong KiCallUserMode, KeUserCallbackDispatcher, SystemRangeStart, KiUserExceptionDispatcher, StackBase, StackLimit;
        public uint BuildVersion, RetpolineStubFunctionTableSize; public ulong RetpolineStubFunctionTable; public uint RetpolineStubOffset, RetpolineStubSize;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 2)] public ulong[] Reserved0;
    }

    delegate IntPtr FunctionTableAccess(IntPtr process, ulong addrBase);
    delegate ulong GetModuleBase(IntPtr process, ulong address);

    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] static extern IntPtr OpenThread(uint access, bool inherit, uint id);
    [DllImport("kernel32.dll")] static extern uint SuspendThread(IntPtr thread);
    [DllImport("kernel32.dll")] static extern uint ResumeThread(IntPtr thread);
    [DllImport("kernel32.dll")] static extern bool GetThreadContext(IntPtr thread, IntPtr context);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern uint GetModuleFileName(IntPtr module, StringBuilder name, int size);
    [DllImport("dbghelp.dll")] static extern bool SymInitialize(IntPtr process, string? path, bool invade);
    [DllImport("dbghelp.dll")]
    static extern bool StackWalk64(uint machine, IntPtr process, IntPtr thread, ref STACKFRAME64 frame, IntPtr context,
        IntPtr readMemory, FunctionTableAccess functionTable, GetModuleBase moduleBase, IntPtr translate);
    [DllImport("dbghelp.dll")] static extern IntPtr SymFunctionTableAccess64(IntPtr process, ulong addrBase);
    [DllImport("dbghelp.dll")] static extern ulong SymGetModuleBase64(IntPtr process, ulong address);
    [DllImport("dbghelp.dll")] static extern bool SymFromAddr(IntPtr process, ulong address, out ulong displacement, IntPtr symbol);
}
