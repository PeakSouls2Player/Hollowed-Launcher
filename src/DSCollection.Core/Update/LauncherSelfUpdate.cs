using System.Diagnostics;

namespace DSCollection.Core.Update;

/// <summary>
/// Updating the launcher's own files. A running DSCollection.exe holds its exe (with the embedded .pck) and its .NET
/// folder open, so it cannot replace them. Instead it copies itself (the exe and its data_* folder, about 100 MB) to
/// %TEMP%, starts that copy as the helper (<c>DSCollection.exe --headless</c> with <see cref="ApplyVariable"/> set) and quits.
/// The helper waits for it to exit, swaps the staged files in with <see cref="UpdateTransaction"/> (all or nothing),
/// starts the new launcher and watches it: if it dies within <see cref="HealthWindow"/> the helper rolls back and
/// starts the old one again. The helper runs from the launcher assembly's module initializer, before any scene loads
/// (src/DSCollection.Launcher/Update/UpdateHelperEntry.cs).
/// </summary>
public static class LauncherSelfUpdate
{
    public const string ExeName = "DSCollection.exe";
    public const string ApplyFlag = "--dsc-update-apply";
    /// <summary>The helper's job, "&lt;install root&gt;|&lt;launcher pid&gt;". An environment variable, because a Godot-hosted .NET
    /// does not see the process's command line (Environment.GetCommandLineArgs holds only the assembly).</summary>
    public const string ApplyVariable = "DSC_UPDATE_APPLY";
    public const string PendingFile = "pending.json";
    public const string NoticeFile = "notice.txt";
    public static TimeSpan HealthWindow { get; set; } = TimeSpan.FromSeconds(20);
    public static TimeSpan WaitForExit { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>The folder of the exported launcher (holding DSCollection.exe), or null in the editor or a dev run (no self-update there). DSC_UPDATE_ROOT overrides it (tests).</summary>
    public static string? InstallRoot
    {
        get
        {
            if (Environment.GetEnvironmentVariable("DSC_UPDATE_ROOT") is { Length: > 0 } env) return env;
            string? exe = Environment.ProcessPath;
            return exe != null && Path.GetFileName(exe).Equals(ExeName, StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(exe) : null;
        }
    }

    /// <summary>Saves the staged plan for the helper.</summary>
    public static void SavePending(UpdateFolder f, UpdatePlan plan) => UpdateFolder.Write(Path.Combine(f.Dir, PendingFile), plan);

    /// <summary>
    /// Copies the launcher to a temp folder and starts the helper there. The caller quits right after. Returns the helper process.
    /// </summary>
    public static Process StartHelper(string installRoot, int launcherPid)
    {
        string temp = Path.Combine(Path.GetTempPath(), "dsc-update-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(temp);
        File.Copy(Path.Combine(installRoot, ExeName), Path.Combine(temp, ExeName));
        foreach (var dir in Directory.GetDirectories(installRoot, "data_*"))
            CopyTree(dir, Path.Combine(temp, Path.GetFileName(dir)));
        var psi = new ProcessStartInfo(Path.Combine(temp, ExeName)) { UseShellExecute = false, WorkingDirectory = temp, CreateNoWindow = true };
        foreach (var a in new[] { "--headless", "--", ApplyFlag }) psi.ArgumentList.Add(a);
        psi.Environment[ApplyVariable] = installRoot + "|" + launcherPid;
        return Process.Start(psi) ?? throw new UpdateException("could not start the update helper");
    }

    static void CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
        foreach (var d in Directory.GetDirectories(from)) CopyTree(d, Path.Combine(to, Path.GetFileName(d)));
    }

    /// <summary>The helper's job from <see cref="ApplyVariable"/>, or null when this process is not the helper.</summary>
    public static (string Root, int? WaitPid)? HelperJob(string? value)
    {
        if (string.IsNullOrEmpty(value)) return null;
        int bar = value.LastIndexOf('|');
        string root = bar >= 0 ? value[..bar] : value;
        int? pid = bar >= 0 && int.TryParse(value[(bar + 1)..], out int p) ? p : null;
        return root.Length > 0 ? (root, pid) : null;
    }

    public enum HelperResult { Updated, RolledBack, Refused, Failed }

    /// <summary>
    /// The helper's work. <paramref name="start"/> starts the launcher at a path and returns its process (tests pass a
    /// stand-in); null skips the restart and the health watch.
    /// </summary>
    public static HelperResult RunHelper(string root, int? waitPid, Func<string, Process?>? start = null, Func<string?>? guard = null)
    {
        var f = new UpdateFolder(root);
        start ??= DefaultStart;
        try
        {
            if (waitPid is { } pid) WaitGone(pid);
            using var _ = f.Lock();
            UpdateTransaction.Recover(f);
            string pendingPath = Path.Combine(f.Dir, PendingFile);
            if (UpdateFolder.Read<UpdatePlan>(pendingPath) is not { } plan)
            {
                f.AppendLog("helper: nothing pending");
                Restart(f, start, watch: false);
                return HelperResult.Refused;
            }
            if ((guard ?? (() => UpdateGuard.Blocker()))() is { } why)
            {
                f.AppendLog("helper: refused: " + why);
                Notice(f, "The launcher update waits: " + why);
                Restart(f, start, watch: false);
                return HelperResult.Refused;
            }
            UpdateTransaction.Commit(f, plan);
            File.Delete(pendingPath);
            if (Restart(f, start, watch: true)) { Notice(f, $"Updated to {plan.To.Version}."); return HelperResult.Updated; }
            f.AppendLog($"helper: the new launcher exited within {HealthWindow.TotalSeconds:0} s; rolling back");
            UpdateTransaction.RollBack(f);
            Notice(f, $"Version {plan.To.Version} did not start, so the launcher went back to {plan.FromVersion ?? "the previous version"}. It will not be offered again until a newer one is out.");
            Restart(f, start, watch: false);
            return HelperResult.RolledBack;
        }
        catch (Exception e) when (e is UpdateException or IOException or UnauthorizedAccessException)
        {
            f.AppendLog("helper failed: " + e.Message);
            Notice(f, "The launcher update did not finish: " + e.Message);
            try { Restart(f, start, watch: false); } catch (Exception) { }
            return HelperResult.Failed;
        }
    }

    static void WaitGone(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            if (!p.WaitForExit(WaitForExit)) throw new UpdateException("the launcher did not close, so the update was not applied");
        }
        catch (ArgumentException) { }   // already gone
    }

    /// <summary>Starts the launcher; with <paramref name="watch"/>, true unless it exits with an error inside the health window.</summary>
    static bool Restart(UpdateFolder f, Func<string, Process?> start, bool watch)
    {
        using var p = start(Path.Combine(f.Root, ExeName));
        if (!watch || p is null) return true;
        if (!p.WaitForExit(HealthWindow)) return true;
        return p.ExitCode == 0;
    }

    static Process? DefaultStart(string exe) =>
        File.Exists(exe) ? Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe)! }) : null;

    static void Notice(UpdateFolder f, string text)
    {
        try { Directory.CreateDirectory(f.Dir); File.WriteAllText(Path.Combine(f.Dir, NoticeFile), text); } catch (IOException) { }
    }

    /// <summary>A message the helper left for the launcher (shown once, then cleared), or null.</summary>
    public static string? TakeNotice(string root)
    {
        string p = Path.Combine(root, UpdateFormat.StateFolder, NoticeFile);
        try
        {
            if (!File.Exists(p)) return null;
            string t = File.ReadAllText(p);
            File.Delete(p);
            return t;
        }
        catch (IOException) { return null; }
    }
}
