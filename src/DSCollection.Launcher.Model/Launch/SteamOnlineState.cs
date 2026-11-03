using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using System.Text;
using DSCollection.Core.Common;
using DSCollection.Core.Launch;

namespace DSCollection.Launcher.Model.Launch;

/// <summary>What the launcher can tell about Steam's connection. <see cref="Unknown"/> counts as online everywhere.</summary>
public enum SteamMode
{
    /// <summary>The signals are missing, contradict each other or could not be read. Treat as online (fail closed).</summary>
    Unknown,
    /// <summary>The signed-in Steam user is not in offline mode: a game started now can reach FromSoftware's servers.</summary>
    Online,
    /// <summary>Steam runs with the signed-in user in offline mode: games cannot sign in to FromSoftware's servers.</summary>
    Offline,
}

/// <summary>One thing the probe looked at: where, what it saw, and what the probe took it to mean.</summary>
public sealed record SteamSignal(string Source, string Observed, string Meaning);

/// <summary>
/// The raw inputs of the Steam probe, read once from disk, the registry and the process list (see
/// <see cref="SteamSources"/>). A plain record so tests can feed fake files and registry values.
/// </summary>
public sealed record SteamProbeInputs
{
    /// <summary>The Steam folder the probe used (registry SteamPath, else the launcher setting).</summary>
    public string? SteamRoot { get; init; }

    /// <summary>The text of Steam\config\loginusers.vdf; null when the file is missing.</summary>
    public string? LoginUsersVdf { get; init; }

    /// <summary>Why loginusers.vdf could not be read (it exists but reading failed).</summary>
    public string? LoginUsersError { get; init; }

    /// <summary>True when HKCU\Software\Valve\Steam could be read at all (false off Windows or when the key is missing).</summary>
    public bool RegistryAvailable { get; init; }

    /// <summary>HKCU\Software\Valve\Steam "AutoLoginUser": the account name Steam signs in with when it starts.</summary>
    public string? AutoLoginUser { get; init; }

    /// <summary>HKCU\Software\Valve\Steam\ActiveProcess "pid": the running Steam client's process id, 0 when it is not running.</summary>
    public int? ActiveProcessPid { get; init; }

    /// <summary>HKCU\Software\Valve\Steam\ActiveProcess "ActiveUser": the signed-in account id (32 bit), 0 when nobody is signed in.</summary>
    public uint? ActiveUser { get; init; }

    /// <summary>Whether a Steam client process is running (the registry pid is alive and is steam.exe, or one is found by name). Null = not checked.</summary>
    public bool? SteamProcessRunning { get; init; }

    /// <summary>What the recorded pid named when it was looked up ("steam", another program, "(not running)"); for the log.</summary>
    public string? RecordedPidProcess { get; init; }

    /// <summary>
    /// Whether the recorded pid is listed as a steam.exe of this process's Windows session in the process list read by
    /// name (a different Windows call than the pid lookup behind <see cref="SteamProcessRunning"/>). Null = not checked.
    /// </summary>
    public bool? RecordedPidListed { get; init; }

    /// <summary>The first look's result when the probe looked twice (it waits and looks again when Steam seemed not to run); for the log.</summary>
    public string? FirstLook { get; init; }

    /// <summary>
    /// What the probe changed when the record named no running steam.exe while one ran ("pid 30444 -> 1832"; see
    /// <see cref="DSCollection.Core.Launch.SteamRecord"/>); for the log. Null when it changed nothing.
    /// </summary>
    public string? HealedRecord { get; init; }

    /// <summary>Why the registry or the process list could not be read.</summary>
    public string? RegistryError { get; init; }
}

/// <summary>How strict the probe is.</summary>
public sealed record SteamProbeOptions
{
    /// <summary>
    /// Require a running Steam client signed in as the user whose offline flag is read (default true). Without a running
    /// client, loginusers.vdf only says how Steam will try to start, and a start whose offline sign-in fails can end up
    /// online. Set false only to report "Steam will start offline" in a settings screen; never for the guard.
    /// </summary>
    public bool RequireRunningClient { get; init; } = true;

    public static SteamProbeOptions Default { get; } = new();
}

/// <summary>
/// Whether Steam is in offline mode, from the signals Steam leaves on a Windows PC (docs/research/offline-guard.md):
/// <list type="bullet">
/// <item>Steam\config\loginusers.vdf, the signed-in user's <c>"WantsOfflineMode" "1"</c>: Steam writes it when "Go Offline..."
/// is chosen and starts offline while it is set (community-documented, inferred; not checked on Michael's PC).</item>
/// <item>HKCU\Software\Valve\Steam\ActiveProcess <c>pid</c> and <c>ActiveUser</c>: the running client and the signed-in account
/// (inferred from community tools). They pick which loginusers.vdf entry is the live one; they do not say online or offline.</item>
/// <item>The process list: the client really runs (a stale pid after a crash does not count).</item>
/// </list>
/// Anything missing, unreadable or contradictory gives <see cref="SteamMode.Unknown"/>, which every caller treats as online.
/// </summary>
public sealed record SteamOnlineState(SteamMode Mode, string Summary, IReadOnlyList<SteamSignal> Signals)
{
    /// <summary>Steam's account id 0 as a SteamID64 (individual account, public universe): SteamID64 = this + account id.</summary>
    public const ulong SteamId64Base = 76561197960265728UL;

    /// <summary>What to tell the player when the run is not confirmed offline.</summary>
    public const string HowToGoOffline =
        "To go offline: in the Steam window choose Steam > Go Offline..., then Restart in Offline Mode, and launch again. " +
        "Steam must have signed in online on this PC once with \"Remember me\" ticked, or it cannot start offline.";

    public bool IsOffline => Mode == SteamMode.Offline;

    /// <summary>The account the decision was about (loginusers.vdf AccountName), when one was found.</summary>
    public string? AccountName { get; init; }

    /// <summary>A probe that could not run at all: unknown, counted as online.</summary>
    public static SteamOnlineState Failed(string why) =>
        new(SteamMode.Unknown, $"Steam's state could not be read ({why})", [new SteamSignal("probe", why, "unknown: counts as online")]);

    /// <summary>Reads the real signals (registry, loginusers.vdf, process list) and evaluates them. Never throws.</summary>
    public static SteamOnlineState Probe(string? steamRootSetting = null, SteamProbeOptions? options = null)
    {
        SteamOnlineState state;
        try { state = Evaluate(SteamSources.Read(steamRootSetting), options); }
        catch (Exception ex) { state = Failed($"{ex.GetType().Name}: {ex.Message}"); }
        Log(state);
        return state;
    }

    /// <summary>logs\steam-check.log in the launcher folder: every real probe with what it saw, so a wrong answer can be traced.</summary>
    public static string LogPath => AppDataPaths.Combine("logs", "steam-check.log");

    const long LogLimit = 256 * 1024;

    static void Log(SteamOnlineState state)
    {
        try
        {
            string path = LogPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var info = new FileInfo(path);
            if (info.Exists && info.Length > LogLimit) File.Move(path, path + ".old", overwrite: true);
            var sb = new StringBuilder();
            sb.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture))
              .Append(" pid ").Append(Environment.ProcessId).Append(' ').Append(state.Mode).Append(": ").AppendLine(state.Summary);
            foreach (var x in state.Signals) sb.Append("    ").Append(x.Source).Append(" = ").Append(x.Observed).Append(" (").Append(x.Meaning).AppendLine(")");
            File.AppendAllText(path, sb.ToString());
        }
        catch (Exception) { } // the log never stops a launch (in a test host it goes to the DSC_DATA_DIR temp folder, or AppDataPaths throws)
    }

    /// <summary>The decision from already read inputs. Pure: tests call it with fake files and registry values.</summary>
    public static SteamOnlineState Evaluate(SteamProbeInputs inputs, SteamProbeOptions? options = null)
    {
        options ??= SteamProbeOptions.Default;
        var signals = new List<SteamSignal>();
        string vdfPath = inputs.SteamRoot is { Length: > 0 } root ? Path.Combine(root, "config", "loginusers.vdf") : @"Steam\config\loginusers.vdf";

        SteamOnlineState Unknown(string why) => new(SteamMode.Unknown, why, signals);

        // ---- the client: running, and who is signed in
        if (inputs.RegistryAvailable)
        {
            signals.Add(new SteamSignal(@"HKCU\Software\Valve\Steam\ActiveProcess pid", inputs.ActiveProcessPid?.ToString(CultureInfo.InvariantCulture) ?? "(missing)",
                inputs.ActiveProcessPid is > 0 ? "Steam recorded a running client" : "no running client recorded"));
            signals.Add(new SteamSignal(@"HKCU\Software\Valve\Steam\ActiveProcess ActiveUser", inputs.ActiveUser?.ToString(CultureInfo.InvariantCulture) ?? "(missing)",
                inputs.ActiveUser is > 0 ? $"signed-in account (SteamID64 {SteamId64Base + inputs.ActiveUser.Value})" : "nobody signed in"));
            signals.Add(new SteamSignal(@"HKCU\Software\Valve\Steam AutoLoginUser", inputs.AutoLoginUser ?? "(missing)", "the account Steam signs in with when it starts"));
        }
        else
            signals.Add(new SteamSignal(@"HKCU\Software\Valve\Steam", inputs.RegistryError ?? "not readable", "the running client and its user cannot be checked"));
        if (inputs.SteamProcessRunning is bool running)
            signals.Add(new SteamSignal("process list", (running ? "steam.exe running" : "steam.exe not running") + (inputs.RecordedPidProcess is { } named ? $" (the recorded pid is {named})" : ""),
                running ? "the client is up" : "Steam is not running"));
        else
            signals.Add(new SteamSignal("process list", "not checked", "unknown whether Steam runs"));
        if (inputs.RecordedPidListed is bool listed)
            signals.Add(new SteamSignal("process list by name, this Windows session", listed ? "the recorded pid is a steam.exe" : "the recorded pid is not a steam.exe", "a second look at the recorded pid"));
        if (inputs.FirstLook is { } first)
            signals.Add(new SteamSignal("first look", first, "looked again after a short wait"));
        if (inputs.HealedRecord is { } healed)
            signals.Add(new SteamSignal(@"HKCU\Software\Valve\Steam\ActiveProcess pid", healed, "the record named no running steam.exe; pointed it at the running one"));

        // ---- loginusers.vdf
        if (inputs.LoginUsersError is { } readError)
        {
            signals.Add(new SteamSignal(vdfPath, $"unreadable: {readError}", "unknown"));
            return Unknown($"{vdfPath} could not be read ({readError})");
        }
        if (inputs.LoginUsersVdf == null)
        {
            signals.Add(new SteamSignal(vdfPath, "missing", "unknown: wrong Steam folder, or Steam never signed in here"));
            return Unknown($"{vdfPath} was not found (is the Steam folder in Settings right?)");
        }
        List<LoginUser> users;
        try { users = LoginUser.Parse(inputs.LoginUsersVdf); }
        catch (FormatException ex)
        {
            signals.Add(new SteamSignal(vdfPath, $"not readable as Valve KeyValues text: {ex.Message}", "unknown"));
            return Unknown($"{vdfPath} could not be parsed ({ex.Message})");
        }
        signals.Add(new SteamSignal(vdfPath, $"{users.Count} account(s): " + string.Join(", ", users.Select(u => u.Describe())), "WantsOfflineMode 1 = that account starts and stays offline"));
        if (users.Count == 0) return Unknown($"{vdfPath} lists no Steam account");

        // ---- which account is the live one
        // A steam.exe with no pid in this Windows user's ActiveProcess key is not this user's client (or the record is
        // stale), so its ActiveUser says nothing: not counted as up.
        bool clientUp = inputs.SteamProcessRunning == true && (!inputs.RegistryAvailable || inputs.ActiveProcessPid is > 0);
        // The pid lookup said the recorded pid is not a live steam.exe, but the process list read by name shows exactly
        // that pid as a steam.exe of this Windows session: the lookup missed it (Michael's PC 2026-10-30: Steam ran offline
        // the whole time, the registry pid named it, and the launcher still said "not running"). Only the recorded pid
        // itself counts, never just any steam.exe: after a crash the record is stale (its ActiveUser too) while a new
        // client starts up. A pid that names another program is a stale record, so it never gets here.
        if (!clientUp && inputs.RegistryAvailable && inputs.SteamProcessRunning != true && inputs.ActiveProcessPid is > 0
            && inputs.ActiveUser is > 0 && inputs.RecordedPidListed == true)
        {
            clientUp = true;
            signals.Add(new SteamSignal("process list", "the pid lookup missed the recorded pid, but the process list by name shows it as a steam.exe of this Windows session",
                "counted as this user's running client"));
        }
        LoginUser? user;
        if (clientUp && inputs.RegistryAvailable)
        {
            if (inputs.ActiveUser is not > 0)
                return Unknown("Steam is running but nobody is signed in (it is at its sign-in window), so it is not known whether it will be offline");
            ulong id64 = SteamId64Base + inputs.ActiveUser.Value;
            user = users.FirstOrDefault(u => u.SteamId64 == id64);
            if (user == null)
                return Unknown($"the signed-in Steam account ({id64}) is not in {vdfPath}");
        }
        else
        {
            if (options.RequireRunningClient)
            {
                string why = clientUp
                    ? "Steam is running but its signed-in account cannot be read from the registry"
                    : inputs.SteamProcessRunning == true ? "a steam.exe runs, but this Windows user's Steam registry records no running client"
                    : inputs.SteamProcessRunning == false ? "Steam is not running" : "it cannot be checked whether Steam is running";
                // Report what Steam would do anyway, so the message can say "start Steam first".
                var next = PickStartupUser(users, inputs.AutoLoginUser);
                string hint = next is { WantsOffline: true } ? $"; it is set to start offline for {next.AccountName}, so start Steam first and launch again" : "";
                return Unknown(why + hint) with { AccountName = next?.AccountName };
            }
            user = PickStartupUser(users, inputs.AutoLoginUser);
            if (user == null) return Unknown($"{vdfPath} has several accounts and none is marked as the one Steam signs in with");
        }

        if (user.WantsOfflineRaw is { } raw && raw != "0" && raw != "1")
            return Unknown($"{vdfPath}: WantsOfflineMode of {user.AccountName} is \"{raw}\", not 0 or 1") with { AccountName = user.AccountName };
        string who = string.IsNullOrEmpty(user.AccountName) ? user.SteamId64.ToString(CultureInfo.InvariantCulture) : user.AccountName;
        string tense = clientUp ? "runs" : "will start";
        return user.WantsOffline
            ? new SteamOnlineState(SteamMode.Offline, $"Steam {tense} in offline mode for {who}", signals) { AccountName = user.AccountName }
            : new SteamOnlineState(SteamMode.Online, $"Steam {tense} online for {who} (offline mode is off)", signals) { AccountName = user.AccountName };
    }

    /// <summary>The account Steam signs in with when it starts: AutoLoginUser, else MostRecent, else the only one.</summary>
    static LoginUser? PickStartupUser(List<LoginUser> users, string? autoLoginUser)
    {
        if (!string.IsNullOrEmpty(autoLoginUser) && users.FirstOrDefault(u => string.Equals(u.AccountName, autoLoginUser, StringComparison.OrdinalIgnoreCase)) is { } a)
            return a;
        var recent = users.Where(u => u.MostRecent).ToList();
        if (recent.Count == 1) return recent[0];
        return users.Count == 1 ? users[0] : null;
    }

    /// <summary>One account in loginusers.vdf.</summary>
    public sealed record LoginUser(ulong SteamId64, string AccountName, bool MostRecent, string? WantsOfflineRaw, string? SkipOfflineModeWarningRaw)
    {
        public bool WantsOffline => WantsOfflineRaw == "1";

        public string Describe() =>
            $"{(AccountName.Length > 0 ? AccountName : SteamId64.ToString(CultureInfo.InvariantCulture))} (WantsOfflineMode {WantsOfflineRaw ?? "missing"}" +
            $"{(MostRecent ? ", MostRecent" : "")}{(SkipOfflineModeWarningRaw == "1" ? ", SkipOfflineModeWarning" : "")})";

        /// <summary>The accounts under "users" (keys are compared ignoring case: older clients wrote "mostrecent").</summary>
        public static List<LoginUser> Parse(string vdf)
        {
            var root = VdfText.Parse(vdf);
            var usersNode = root.FirstOrDefault(kv => kv.Key.Equals("users", StringComparison.OrdinalIgnoreCase)).Value as List<KeyValuePair<string, object>>;
            if (usersNode == null) throw new FormatException("no \"users\" section");
            var list = new List<LoginUser>();
            foreach (var (key, value) in usersNode)
            {
                if (value is not List<KeyValuePair<string, object>> body) continue;
                if (!ulong.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out ulong id)) continue;
                string? Get(string k) => body.LastOrDefault(kv => kv.Key.Equals(k, StringComparison.OrdinalIgnoreCase)).Value as string;
                list.Add(new LoginUser(id, Get("AccountName") ?? "", Get("MostRecent") == "1", Get("WantsOfflineMode"), Get("SkipOfflineModeWarning")));
            }
            return list;
        }
    }
}

/// <summary>Valve's KeyValues text (the .vdf format): "key" "value" pairs and "key" { ... } blocks, // comments.</summary>
static class VdfText
{
    public static List<KeyValuePair<string, object>> Parse(string text)
    {
        int i = 0;
        var result = ParseBlock(text, ref i, topLevel: true);
        return result;
    }

    static List<KeyValuePair<string, object>> ParseBlock(string s, ref int i, bool topLevel)
    {
        var list = new List<KeyValuePair<string, object>>();
        while (true)
        {
            var key = Token(s, ref i);
            if (key == null)
            {
                if (topLevel) return list;
                throw new FormatException("a block is not closed");
            }
            if (key is { Brace: '}' })
            {
                if (topLevel) throw new FormatException("unexpected '}'");
                return list;
            }
            if (key.Brace != null) throw new FormatException($"unexpected '{key.Brace}' at {i}");
            var value = Token(s, ref i) ?? throw new FormatException($"\"{key.Text}\" has no value");
            if (value.Brace == '{') list.Add(new(key.Text!, ParseBlock(s, ref i, topLevel: false)));
            else if (value.Brace != null) throw new FormatException($"unexpected '{value.Brace}' after \"{key.Text}\"");
            else list.Add(new(key.Text!, value.Text!));
        }
    }

    sealed record Tok(string? Text, char? Brace);

    static Tok? Token(string s, ref int i)
    {
        while (i < s.Length)
        {
            char c = s[i];
            if (char.IsWhiteSpace(c) || c == '﻿') { i++; continue; }
            if (c == '/' && i + 1 < s.Length && s[i + 1] == '/') { while (i < s.Length && s[i] != '\n') i++; continue; }
            break;
        }
        if (i >= s.Length) return null;
        char ch = s[i];
        if (ch is '{' or '}') { i++; return new Tok(null, ch); }
        var sb = new StringBuilder();
        if (ch == '"')
        {
            i++;
            while (true)
            {
                if (i >= s.Length) throw new FormatException("a quoted string is not closed");
                char q = s[i++];
                if (q == '"') break;
                if (q == '\\' && i < s.Length)
                {
                    char e = s[i++];
                    sb.Append(e switch { 'n' => '\n', 't' => '\t', _ => e });
                }
                else sb.Append(q);
            }
            return new Tok(sb.ToString(), null);
        }
        while (i < s.Length && !char.IsWhiteSpace(s[i]) && s[i] is not ('{' or '}' or '"')) sb.Append(s[i++]);
        return new Tok(sb.ToString(), null);
    }
}

/// <summary>Reads the probe's inputs on the real PC. Each part that fails is recorded in the inputs, never thrown.</summary>
public static class SteamSources
{
    public const string SteamKey = @"Software\Valve\Steam";
    public const string ActiveProcessKey = @"Software\Valve\Steam\ActiveProcess";

    public static SteamProbeInputs Read(string? steamRootSetting)
    {
        var inputs = OperatingSystem.IsWindows() ? ReadRegistry() : new SteamProbeInputs { RegistryError = "not Windows" };
        // Registry SteamPath is the folder Steam really runs from (it writes it with '/' separators).
        string? root = inputs.SteamRoot is { Length: > 0 } r ? Path.GetFullPath(r.Replace('/', Path.DirectorySeparatorChar)) : steamRootSetting;
        inputs = WithProcesses(inputs);
        if (inputs.SteamProcessRunning != true && OperatingSystem.IsWindows())
        {
            // Steam rewrites ActiveProcess while it reconnects or restarts: look once more before saying it is not running.
            string first = $"pid {inputs.ActiveProcessPid?.ToString(CultureInfo.InvariantCulture) ?? "(missing)"}: "
                + (inputs.SteamProcessRunning switch { true => "steam.exe running", false => "steam.exe not running", null => "not checked" })
                + (inputs.RecordedPidProcess is { } named ? $" (the recorded pid is {named})" : "")
                + (inputs.RecordedPidListed is bool listed ? listed ? ", listed by name" : ", not listed by name" : "");
            Thread.Sleep(RetryDelay);
            inputs = WithProcesses(ReadRegistry()) with { FirstLook = first };
            // Still no live client in the record while a steam.exe runs: the record is stale (inside the Claude app, a private
            // copy that never follows Steam). Point it at the running client and look again.
            if (inputs.RegistryAvailable && inputs.SteamProcessRunning != true
                && SteamRecord.PidToHeal(inputs.ActiveProcessPid, SteamRecord.LiveSteamPids()) is int live && SteamRecord.TryWritePid(live))
            {
                string healed = $"pid {inputs.ActiveProcessPid?.ToString(CultureInfo.InvariantCulture) ?? "(missing)"} -> {live}";
                inputs = WithProcesses(ReadRegistry()) with { FirstLook = first, HealedRecord = healed };
            }
        }
        inputs = inputs with { SteamRoot = root };
        if (string.IsNullOrEmpty(root)) return inputs;
        string vdf = Path.Combine(root, "config", "loginusers.vdf");
        try { return inputs with { LoginUsersVdf = File.Exists(vdf) ? File.ReadAllText(vdf) : null }; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return inputs with { LoginUsersError = ex.Message }; }
    }

    static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(400);

    static SteamProbeInputs WithProcesses(SteamProbeInputs inputs)
    {
        var (running, named) = IsSteamRunning(inputs.ActiveProcessPid);
        return inputs with { SteamProcessRunning = running, RecordedPidProcess = named, RecordedPidListed = ListedAsSteamInThisSession(inputs.ActiveProcessPid) };
    }

    [SupportedOSPlatform("windows")]
    static SteamProbeInputs ReadRegistry()
    {
        try
        {
            using var steam = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(SteamKey);
            if (steam == null) return new SteamProbeInputs { RegistryError = $@"HKCU\{SteamKey} is missing (Steam not installed for this Windows user?)" };
            using var active = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(ActiveProcessKey);
            return new SteamProbeInputs
            {
                RegistryAvailable = true,
                SteamRoot = steam.GetValue("SteamPath") as string,
                AutoLoginUser = steam.GetValue("AutoLoginUser") as string,
                ActiveProcessPid = active?.GetValue("pid") is int pid ? pid : null,
                ActiveUser = active?.GetValue("ActiveUser") is int user ? unchecked((uint)user) : null,
            };
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        { return new SteamProbeInputs { RegistryError = ex.Message }; }
    }

    /// <summary>
    /// The pid lookup, with the name it found (for the log). <see cref="SteamOnlineState.Evaluate"/> may still count the
    /// client as up when this misses a pid that <see cref="ListedAsSteamInThisSession"/> finds.
    /// With a pid recorded: true only when it is a live steam.exe. A recorded pid that is dead or another program is a stale
    /// record (Steam crashed), and its ActiveUser is stale too, so this is false even when some other steam.exe runs (e.g.
    /// another Windows user's, whose account is not the one in this user's registry). With no pid recorded: whether any
    /// steam.exe runs (only reported; the guard needs the registry anyway). Null when it cannot be told.
    /// </summary>
    static (bool? Running, string? Named) IsSteamRunning(int? pid)
    {
        try
        {
            if (pid is > 0)
            {
                Process p;
                try { p = Process.GetProcessById(pid.Value); }
                catch (ArgumentException) { return (false, "(not running)"); } // a stale pid after a crash
                using (p)
                {
                    string name;
                    try { name = p.ProcessName; }
                    catch (InvalidOperationException) { return (false, "(exited)"); }
                    if (!name.Equals("steam", StringComparison.OrdinalIgnoreCase)) return (false, name);
                    // HasExited needs to open the process; a steam.exe it cannot open still runs (it is in the process list).
                    try { return (!p.HasExited, name); }
                    catch (System.ComponentModel.Win32Exception) { return (null, name + " (could not be opened)"); } // the by-name list decides
                }
            }
            var all = Process.GetProcessesByName("steam");
            bool any = all.Length > 0;
            foreach (var x in all) x.Dispose();
            return (any, null);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or PlatformNotSupportedException) { return (null, null); }
    }

    /// <summary>
    /// Whether the recorded pid is a steam.exe of this process's Windows session in the process list read by name (no
    /// handle to the process is needed). Null when there is no pid or it cannot be told.
    /// </summary>
    static bool? ListedAsSteamInThisSession(int? pid)
    {
        if (pid is not > 0) return null;
        try
        {
            using var self = Process.GetCurrentProcess();
            int session = self.SessionId;
            var all = Process.GetProcessesByName("steam");
            try { return all.Any(x => { try { return x.Id == pid.Value && x.SessionId == session; } catch (InvalidOperationException) { return false; } }); }
            finally { foreach (var x in all) x.Dispose(); }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or PlatformNotSupportedException) { return null; }
    }
}
