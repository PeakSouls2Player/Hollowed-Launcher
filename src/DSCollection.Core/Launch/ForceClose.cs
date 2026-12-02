using System.Diagnostics;
using System.Runtime.InteropServices;
using DSCollection.Core.Model;

namespace DSCollection.Core.Launch;

/// <summary>
/// The launcher's Exit: ends every Collection game that runs and every process the launcher started (me3, the frame
/// generation helper, a co-op launcher, and whatever those started), at once, without waiting for a save. Steam and
/// other programs are never touched: only the games by their process names and the launcher's own descendants.
/// </summary>
public static class ForceClose
{
    /// <summary>One process to end: its id, name and why it is on the list.</summary>
    public sealed record Target(int Id, string Name, string Why);

    /// <summary>
    /// What <see cref="Run"/> would end: the games (and their own children), then the descendants of
    /// <paramref name="launcherPid"/>. <paramref name="processes"/> is (id, parent id, name) for every process.
    /// </summary>
    public static IReadOnlyList<Target> Plan(int launcherPid, IReadOnlyList<(int Id, int Parent, string Name)> processes)
    {
        var gameNames = new[] { Game.Dsr, Game.Ds2, Game.Ds3 }
            .ToDictionary(g => GameProcesses.ProcessName(g) + ".exe", g => g, StringComparer.OrdinalIgnoreCase);
        var children = processes.GroupBy(p => p.Parent).ToDictionary(g => g.Key, g => g.ToList());
        var plan = new List<Target>();
        var seen = new HashSet<int> { launcherPid, 0, 4 };

        void AddTree(int root, string why)
        {
            var stack = new Stack<int>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                int id = stack.Pop();
                if (!children.TryGetValue(id, out var kids)) continue;
                foreach (var k in kids)
                {
                    if (k.Id == root || !seen.Add(k.Id)) continue;
                    plan.Add(new(k.Id, k.Name, why));
                    stack.Push(k.Id);
                }
            }
        }

        foreach (var p in processes)
        {
            if (!gameNames.TryGetValue(p.Name, out var game) || !seen.Add(p.Id)) continue;
            plan.Add(new(p.Id, p.Name, $"{Short(game)} is running"));
            AddTree(p.Id, $"started by {Short(game)}");
        }
        AddTree(launcherPid, "started by the launcher");
        return plan;
    }

    static string Short(Game game) => game switch { Game.Dsr => "DSR", Game.Ds2 => "DS2", _ => "DS3" };

    /// <summary>Ends what <see cref="Plan"/> lists for this process and returns one line per process.</summary>
    public static IReadOnlyList<string> Run(int launcherPid)
    {
        var lines = new List<string>();
        DateTime launcherStart;
        try { using var self = Process.GetProcessById(launcherPid); launcherStart = self.StartTime; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { launcherStart = DateTime.MinValue; }
        foreach (var t in Plan(launcherPid, Snapshot()))
        {
            try
            {
                using var p = Process.GetProcessById(t.Id);
                // Windows reuses ids: a process older than the launcher only names it as its parent by chance (its own
                // parent exited and the id came back). Games are matched by name, so they are always ended.
                if (t.Why.StartsWith("started by", StringComparison.Ordinal) && p.StartTime < launcherStart) continue;
                p.Kill(entireProcessTree: true);
                lines.Add($"ended {t.Name} (pid {t.Id}): {t.Why}");
            }
            catch (ArgumentException) { }  // already gone
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
                lines.Add($"could not end {t.Name} (pid {t.Id}): {e.Message}");
            }
        }
        return lines;
    }

    /// <summary>Every process with its parent's id (Toolhelp32), or none off Windows.</summary>
    public static IReadOnlyList<(int Id, int Parent, string Name)> Snapshot()
    {
        var list = new List<(int, int, string)>();
        if (!OperatingSystem.IsWindows()) return list;
        IntPtr snap = CreateToolhelp32Snapshot(0x2 /* TH32CS_SNAPPROCESS */, 0);
        if (snap == new IntPtr(-1)) return list;
        try
        {
            var e = new ProcessEntry32 { dwSize = (uint)Marshal.SizeOf<ProcessEntry32>() };
            for (bool ok = Process32FirstW(snap, ref e); ok; ok = Process32NextW(snap, ref e))
                list.Add(((int)e.th32ProcessID, (int)e.th32ParentProcessID, e.szExeFile));
        }
        finally { CloseHandle(snap); }
        return list;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ProcessEntry32
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry32 entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry32 entry);

    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr handle);
}
