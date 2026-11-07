using DSCollection.Core.Launch;
using DSCollection.Core.Model;
using DSCollection.Core.Saves;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Health;
using DSCollection.Launcher.Model.Launch.Classic;
using DSCollection.Launcher.Model.OneCharacter;
using DSCollection.Launcher.Model.Setup;
using DSCollection.Launcher.UI.Shell;
using DSCollection.Launcher.UI.Shell.Pad;
using Godot;

namespace DSCollection.Launcher.UI;

/// <summary>
/// The first-run setup wizard (<see cref="SetupWizard"/>, <see cref="FirstRunSetup"/>): it opens by itself after the title
/// on a PC that has never finished it (and has no character yet), and from Settings > Health check > Run setup again.
/// It owns the first-run order: play mode, then the character, so neither the chooser nor the "Choose your character"
/// card interrupts it. DSC_PREVIEW_SETUP=welcome|games|steam|mods|playmode|character|ready shows it with sample results
/// (screenshots; nothing is read or changed); DSC_SETUP=1 opens it with the real checks on any data folder.
/// </summary>
public partial class LauncherRoot
{
    SetupWizard _setup = null!;
    bool _setupPadWrapped;

    bool SetupShowing => _setup is { } s && IsInstanceValid(s) && s.Visible;

    /// <summary>Called from _Ready after the bind card, before the title screen is added.</summary>
    void AddSetupWizard()
    {
        _setup = new SetupWizard { ReduceMotion = _ui.ReduceMotion, AutoRepair = !AutomatedRun };
        AddChild(_setup);
        _setup.Environment = () => new SetupEnvironment { Settings = _settings, BootDll = FindBootDll(_settings) };
        var one = _wiring.OneCharacter;
        _setup.ReadCharacter = () => SetupCharacter.Read(one);
        if (OperatingSystem.IsWindows() && !AutomatedRun) _setup.StartSteam = () => new SteamClient().EnsureRunningAsync();
        _setup.PlayModeChosen += mode =>
        {
            SetPlayMode(mode);
            // The wizard explained both modes: Home's first-switch guide has nothing left to say.
            _ui.PlayModeGuideSeen = true;
            _ui.Save();
        };
        _setup.CharacterChosen += (save, c) => _ = SetupBindAsync(save, c);
        if (OperatingSystem.IsWindows()) _setup.ShortcutPresent = () => DesktopShortcut.Exists();
        _setup.Finished += lothric =>
        {
            if (!AutomatedRun)
            {
                try { FirstRunSetup.MarkDone(LauncherSettings.DefaultDirectory, "finished"); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { GD.PushWarning($"setup: {ex.Message}"); }
                if (OperatingSystem.IsWindows() && _setup.WantsDesktopShortcut) AddDesktopShortcut();
            }
            _ = _roster.RefreshAsync(a => PerfProbe.Deferred("LauncherRoot.Setup:55", a).CallDeferred());
            _home.ShowPlayMode(_settings.PlayMode);
            // No character yet: Lothric is where it begins, with Travel under the player's thumb (never started for them).
            if (lothric) SetWorld(Game.Ds3);
            GoTo(0);
            if (PadInput.Device != InputDevice.Mouse) PerfProbe.Deferred("LauncherRoot.Setup:60", () => _pad.FocusDefault()).CallDeferred();
            PerfProbe.Deferred("LauncherRoot.Setup:61", ShowBindIfNeeded).CallDeferred();
        };

        foreach (var settings in _pages.OfType<SettingsPage>())
            settings.SetupRequested += () => OpenSetup();

        // After the title (or at once without it): the title screen is added right after this, so look for it deferred.
        PerfProbe.Deferred("LauncherRoot.Setup:68", () =>
        {
            if (GetChildren().OfType<TitleScreen>().FirstOrDefault() is { } title && _titleShowing)
                title.Continued += () => PerfProbe.Deferred("LauncherRoot.Setup:71", OpenSetupIfNeeded).CallDeferred();
            else OpenSetupIfNeeded();
        }).CallDeferred();
    }

    /// <summary>
    /// The launcher's desktop shortcut (the sun), unless one is there already. An exported build points at its own exe;
    /// a development run at the Godot binary with --path to this project, like scratch\open-launcher.cmd.
    /// </summary>
    void AddDesktopShortcut()
    {
        string exe = OS.GetExecutablePath().Replace('/', '\\');
        var spec = OS.HasFeature("template")
            ? DesktopShortcut.ForExe(exe)
            : DesktopShortcut.ForProject(exe, ProjectSettings.GlobalizePath("res://").Replace('/', '\\'));
        GD.Print(DesktopShortcut.Ensure(spec));
    }

    void OpenSetupIfNeeded()
    {
        string? preview = DevHooks.Enabled ? System.Environment.GetEnvironmentVariable("DSC_PREVIEW_SETUP") : null;
        if (preview is { Length: > 0 }) { PreviewSetup(preview); return; }
        bool asked = System.Environment.GetEnvironmentVariable("DSC_SETUP") == "1";
        if (!asked && (AutomatedRun || !FirstRunSetup.IsNeeded(LauncherSettings.DefaultDirectory))) return;
        if (_inGame || _launching || RunningGame() is not null) return;
        OpenSetup();
    }

    void OpenSetup()
    {
        if (SetupShowing || _launching || _inGame) return;
        WrapPadForSetup();
        // Over the pages, the cards and the chooser; under the focus frame and the travel curtain.
        MoveChild(_setup, GetChildren().OfType<FocusFrame>().FirstOrDefault()?.GetIndex() ?? _curtain.GetIndex());
        _setup.ReduceMotion = _ui.ReduceMotion;
        _setup.Mode = _settings.PlayMode;
        _setup.ModeChosen = _ui.PlayModeChosen;
        _setup.Open();
        _audio.Move();
    }

    /// <summary>The shell's pad layer (bumpers, triggers, Menu) stays still while the wizard is up.</summary>
    void WrapPadForSetup()
    {
        if (_setupPadWrapped || _pad == null) return;
        _setupPadWrapped = true;
        var blocked = _pad.Blocked;
        _pad.Blocked = () => blocked() || SetupShowing;
    }

    async Task SetupBindAsync(string save, CharacterSummary c)
    {
        if (AutomatedRun) { _setup.CharacterDone(c.Name); return; }
        var one = _wiring.OneCharacter;
        CreateResult r;
        try { r = await Task.Run(() => one.Create(save, c.Slot)); }
        catch (Exception ex) { r = CreateResult.Refused(ex.Message); }
        if (!IsInstanceValid(this)) return;
        if (!r.Ok) { _setup.CharacterFailed(r.Message); return; }
        _settings.For(Game.Ds3).SavePath = save;
        _settings.For(Game.Ds3).Slot = c.Slot;
        try { _settings.Save(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { GD.PushWarning(ex.Message); }
        _audio.Confirm();
        _setup.CharacterDone(c.Name);
        _ = _roster.RefreshAsync(a => PerfProbe.Deferred("LauncherRoot.Setup:135", a).CallDeferred());
    }

    /// <summary>DSC_PREVIEW_SETUP: the wizard on one page with sample results (a second library, DSR missing, Steam offline).</summary>
    void PreviewSetup(string page)
    {
        var step = Enum.TryParse<SetupStep>(page, ignoreCase: true, out var s) ? s : SetupStep.Welcome;
        if (page.Equals("playmode", StringComparison.OrdinalIgnoreCase)) step = SetupStep.PlayMode;
        var games = new List<GameFound>
        {
            new(Game.Ds3, GameInfo.Ds3.Name, @"C:\Program Files (x86)\Steam\steamapps\common\DARK SOULS III", "x", "Steam library C:\\Program Files (x86)\\Steam", HealthStatus.Ok, @"C:\Program Files (x86)\Steam\steamapps\common\DARK SOULS III"),
            new(Game.Ds2, GameInfo.Ds2.Name, @"D:\SteamLibrary\steamapps\common\Dark Souls II Scholar of the First Sin", "x", "Steam library D:\\SteamLibrary", HealthStatus.Ok, @"D:\SteamLibrary\steamapps\common\Dark Souls II Scholar of the First Sin"),
            new(Game.Dsr, GameInfo.Dsr.Name, null, null, "not found", HealthStatus.Fail, @"Not in 2 Steam libraries (C:\Program Files (x86)\Steam, D:\SteamLibrary).",
                "Install Dark Souls Remastered through Steam, or pick its folder if it lives somewhere else. You can play the other games without it."),
        };
        var steam = new SteamFound(true, true, false, null, @"C:\Program Files (x86)\Steam\steam.exe", HealthStatus.Ok,
            "Steam is running in offline mode. That is fine: Steam only proves you own the games.");
        var mods = new List<HealthItem>
        {
            new("Mods", Game.Ds3, "DS3 mod", HealthStatus.Ok, "Ready: 1-bonfire + 2-build."),
            new("Mods", Game.Ds2, "DS2 mod", HealthStatus.Ok, @"Ready: mods\ds2\pack."),
            new("Mods", Game.Dsr, "DSR mod", HealthStatus.Ok, @"Ready: mods\dsr."),
            new("Mods", Game.Ds3, "me3 (Mod Engine 3)", HealthStatus.Ok, @"Found at mods\me3\bin\me3.exe."),
            new("Mods", Game.Ds2, "DS2 regulation size", HealthStatus.Ok, "10,286,204 bytes of 10,485,728 (0x9FFFE0); 194 KB to spare."),
            new("Offline", null, "Server block in dscboot.dll", HealthStatus.Ok, "dscboot.dll has dsc_block_servers. Each boot confirms the block took hold or closes the game."),
        };
        var report = new SetupReport(games, steam, mods, [], [], [@"C:\Program Files (x86)\Steam", @"D:\SteamLibrary"]);
        var character = new SetupCharacter(OneCharacterState.NoCharacter, null, @"C:\Users\you\AppData\Roaming\DarkSoulsIII\0110000100000000\BonfireCollection.sl2",
        [
            new(Game.Ds3, 0, "Ashen One", 34, new StartingClassInfo("Knight", 0, null), 6 * 3600 + 1260),
            new(Game.Ds3, 1, "Lothric Alt", 9, new StartingClassInfo("Sorcerer", 7, null), 1980),
        ], null);
        string[] fixedLines =
        [
            @"DS3: remembered C:\Program Files (x86)\Steam\steamapps\common\DARK SOULS III.",
            @"DS2: remembered D:\SteamLibrary\steamapps\common\Dark Souls II Scholar of the First Sin.",
            "Steam's record now names the running steam.exe (1832).",
        ];
        WrapPadForSetup();
        MoveChild(_setup, GetChildren().OfType<FocusFrame>().FirstOrDefault()?.GetIndex() ?? _curtain.GetIndex());
        _setup.Mode = _settings.PlayMode;
        _setup.ModeChosen = step > SetupStep.PlayMode;
        _setup.Preview(report, character, fixedLines, step);
    }
}
