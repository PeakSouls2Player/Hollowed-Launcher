using System.Diagnostics;
using System.Security;
using System.Security.Principal;
using System.Text;
using DSCollection.Core.Model;

namespace DSCollection.Core.Graphics;

/// <summary>
/// The launcher's side of frame gen, and the one-time setup (docs/framegen.md). The driver only takes the Smooth Motion
/// settings from an elevated process, so a scheduled task "DSCollection FrameGen" (the player's own account, highest
/// privileges, no triggers, started on demand) runs dsc-framegen.exe sync from Program Files, where only an
/// administrator can change it. <see cref="Request"/> writes the request, starts the task and waits for its answer;
/// anything that goes wrong returns null and the game boots without frame gen.
/// </summary>
public static class FrameGenTask
{
    public const string TaskName = "DSCollection FrameGen";
    public const string HelperExe = "dsc-framegen.exe";

    public static string InstallDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "DSCollection", "FrameGen");

    public static string InstalledHelper => Path.Combine(InstallDirectory, HelperExe);

    public static readonly TimeSpan DefaultWait = TimeSpan.FromSeconds(5);

    public static bool IsInstalled()
    {
        try { return OperatingSystem.IsWindows() && File.Exists(InstalledHelper) && Schtasks(["/query", "/tn", TaskName], 5000) == 0; }
        catch (Exception) { return false; }
    }

    /// <summary>Starts the task (schtasks /run). False when it is not registered or schtasks fails.</summary>
    public static bool RunTask()
    {
        try { return Schtasks(["/run", "/tn", TaskName], 5000) == 0; }
        catch (Exception) { return false; }
    }

    /// <summary>
    /// Asks the task to apply or restore Smooth Motion for <paramref name="game"/> and waits up to <paramref name="wait"/>
    /// (default 5 s) for the result with this request's nonce. Null when the task did not start or did not answer; never throws.
    /// </summary>
    public static FrameGenResult? Request(Game game, bool apply, TimeSpan? wait = null, Func<bool>? runTask = null, string? directory = null)
    {
        try
        {
            directory ??= FrameGen.DefaultDirectory;
            string nonce = Guid.NewGuid().ToString("N");
            string result = Path.Combine(directory, FrameGenSync.ResultFile);
            if (File.Exists(result)) File.Delete(result);
            FrameGenFiles.WriteAtomic(Path.Combine(directory, FrameGenSync.RequestFile), FrameGenSync.RequestJson(game, apply, nonce));
            if (!(runTask ?? RunTask)()) return null;
            var clock = Stopwatch.StartNew();
            var limit = wait ?? DefaultWait;
            do
            {
                if (FrameGenSync.ReadResult(directory) is { } r && r.Nonce == nonce) return r;
                Thread.Sleep(100);
            } while (clock.Elapsed < limit);
            return null;
        }
        catch (Exception) { return null; }
    }

    /// <summary>The task definition: the given account, highest privileges, no triggers, one minute at most per run.</summary>
    public static string TaskXml(string userSid, string helperPath) => $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo>
            <Description>DSCollection: turns NVIDIA Smooth Motion on for a Dark Souls game's boot and back off after it (docs/framegen.md). Started by the launcher only.</Description>
          </RegistrationInfo>
          <Principals>
            <Principal id="Author">
              <UserId>{SecurityElement.Escape(userSid)}</UserId>
              <LogonType>InteractiveToken</LogonType>
              <RunLevel>HighestAvailable</RunLevel>
            </Principal>
          </Principals>
          <Settings>
            <MultipleInstancesPolicy>Queue</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <AllowHardTerminate>true</AllowHardTerminate>
            <StartWhenAvailable>false</StartWhenAvailable>
            <AllowStartOnDemand>true</AllowStartOnDemand>
            <Enabled>true</Enabled>
            <Hidden>false</Hidden>
            <ExecutionTimeLimit>PT1M</ExecutionTimeLimit>
            <Priority>5</Priority>
          </Settings>
          <Actions Context="Author">
            <Exec>
              <Command>"{SecurityElement.Escape(helperPath)}"</Command>
              <Arguments>sync</Arguments>
            </Exec>
          </Actions>
        </Task>
        """;

    /// <summary>
    /// The elevated install (dsc-framegen.exe install, started by dsc framegen install-task through one UAC prompt):
    /// copies the running helper into Program Files and registers the task for the account running it. 0 on success.
    /// </summary>
    public static int Install(TextWriter log)
    {
        if (!OperatingSystem.IsWindows()) { log.WriteLine("Windows only"); return 2; }
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) { log.WriteLine("needs administrator rights"); return 3; }
        string source = Environment.ProcessPath ?? throw new InvalidOperationException("no process path");
        Directory.CreateDirectory(InstallDirectory);
        if (!string.Equals(Path.GetFullPath(source), Path.GetFullPath(InstalledHelper), StringComparison.OrdinalIgnoreCase))
            File.Copy(source, InstalledHelper, true);
        string xml = Path.Combine(InstallDirectory, "task.xml");
        File.WriteAllText(xml, TaskXml(identity.User!.Value, InstalledHelper), Encoding.Unicode);
        try
        {
            int code = Schtasks(["/create", "/tn", TaskName, "/xml", xml, "/f"], 15000);
            log.WriteLine(code == 0 ? $"registered \"{TaskName}\" running {InstalledHelper}" : $"schtasks /create failed ({code})");
            return code == 0 ? 0 : 4;
        }
        finally { File.Delete(xml); }
    }

    /// <summary>The command an elevated cmd.exe runs to remove the task and the helper (dsc framegen uninstall-task).</summary>
    public static string UninstallCommand() =>
        $"/c schtasks /delete /tn \"{TaskName}\" /f & rmdir /s /q \"{InstallDirectory}\" & rmdir \"{Path.GetDirectoryName(InstallDirectory)}\"";

    static int Schtasks(string[] args, int timeoutMs)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.StandardOutput.ReadToEndAsync();
        p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeoutMs))
        {
            try { p.Kill(); } catch (InvalidOperationException) { }
            return -1;
        }
        return p.ExitCode;
    }
}
