using System.Diagnostics;
using DSCollection.Core.Launch;
using DSCollection.Core.Model;
using DSCollection.Core.Online;
using DSCollection.Launcher.Model;
using DSCollection.Launcher.Model.Launch;
using DSCollection.Launcher.Multiplayer;
using Godot;

namespace DSCollection.Launcher.UI;

/// <summary>
/// The main scene: applies the theme and holds the tabs (Inventory, Multiplayer). Wires the Play buttons to the
/// launch steps and, when a game is switched online in the Multiplayer tab, to its Seamless Co-op session.
/// </summary>
public partial class LauncherRoot : Control
{
    public const string CollectionVersion = "0.1.0-dev";

    public override void _Ready()
    {
        SetAnchorsPreset(LayoutPreset.FullRect);
        Theme = LauncherTheme.Create();
        AddChild(new ColorRect { Color = LauncherTheme.Background, AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore });

        var settings = LauncherSettings.Load();
        var launcher = new GameLauncher(settings);
        launcher.AddStep(new PendingLoadoutStep());

        var tabs = new TabContainer { AnchorRight = 1, AnchorBottom = 1 };
        AddChild(tabs);

        var inventory = new InventoryScreen { Name = "Inventory" };
        inventory.Initialize(settings, launcher);
        tabs.AddChild(inventory);

        var multiplayer = GD.Load<PackedScene>("res://Multiplayer/MultiplayerTab.tscn").Instantiate<MultiplayerTab>();
        multiplayer.Name = "Multiplayer";
        multiplayer.Initialize(MultiplayerOptions(settings));
        tabs.AddChild(multiplayer);

        // Automated screenshots for checking the UI without a person at the screen:
        // DSC_SCREENSHOT=<file.png> [DSC_SCREENSHOT_DELAY=seconds] saves one frame, then quits.
        if (System.Environment.GetEnvironmentVariable("DSC_SCREENSHOT") is { Length: > 0 } shot)
        {
            double delay = double.TryParse(System.Environment.GetEnvironmentVariable("DSC_SCREENSHOT_DELAY"), out var d) ? d : 8;
            GetTree().CreateTimer(delay).Timeout += () =>
            {
                GetViewport().GetTexture().GetImage().SavePng(shot);
                GetTree().Quit();
            };
        }

        // A game set to co-op or private server in the Multiplayer tab starts its way; Offline uses the normal starter.
        launcher.StarterOverride = async (game, ct) =>
            await multiplayer.Hub.PrepareLaunchAsync(game, ct) is { } start ? new FuncStarter($"{multiplayer.Hub.ModeFor(game)} launch", () => start()) : null;

        // Skip logos and title screen: the boot DLL from the auto-boot work, when it is present (Windows only).
        if (OperatingSystem.IsWindows() && FindBootDll(settings) is { } dll)
        {
            var booter = new GameBooter(dll, GameBooter.DefaultWorkDir);
            launcher.Booter = async (game, start, ct) =>
            {
                if (!OperatingSystem.IsWindows()) return "Boot: skipped (Windows only)";
                var result = await booter.BootAsync(game, start, ct: ct);
                return $"Boot: {result.Outcome} ({result.Detail})";
            };
        }
    }

    /// <summary>dscboot.dll: launcher.json BootDll, next to the launcher, or in %LocalAppData%\DSCollection.</summary>
    static string? FindBootDll(LauncherSettings settings)
    {
        string[] candidates =
        [
            settings.BootDll ?? "",
            Path.Combine(AppContext.BaseDirectory, "dscboot.dll"),
            Path.Combine(LauncherSettings.DefaultDirectory, "dscboot.dll"),
        ];
        return candidates.FirstOrDefault(p => p.Length > 0 && File.Exists(p));
    }

    static MultiplayerHubOptions MultiplayerOptions(LauncherSettings settings)
    {
        string tokenFile = Path.Combine(LauncherSettings.DefaultDirectory, "multiplayer.token");
        string modRoot = settings.ModRoot is { Length: > 0 } m ? m
            : Directory.Exists(LauncherSettings.DefaultModRoot) ? LauncherSettings.DefaultModRoot
            : Path.Combine(OS.GetUserDataDir(), "mod");
        Directory.CreateDirectory(modRoot);
        string injector = Path.Combine(LauncherSettings.DefaultDirectory, "ds3os", "Injector.dll");
        return new MultiplayerHubOptions
        {
            ServerUrl = new Uri(System.Environment.GetEnvironmentVariable("DSC_SERVER") ?? "http://localhost:5080/"),
            CollectionVersion = CollectionVersion,
            ModRoot = modRoot,
            GameDirectories = GameInfo.All.ToDictionary(g => g.Game, g => settings.ExeDirOf(g.Game)),
            GameExecutables = GameInfo.All.ToDictionary(g => g.Game, g => settings.ExePathOf(g.Game)),
            Ds3osInjectorPath = File.Exists(injector) ? injector : null,
            LoadToken = () => File.Exists(tokenFile) ? File.ReadAllText(tokenFile) : null,
            SaveToken = token =>
            {
                Directory.CreateDirectory(LauncherSettings.DefaultDirectory);
                if (token is null) File.Delete(tokenFile);
                else File.WriteAllText(tokenFile, token);
            },
            OpenBrowser = url => OS.ShellOpen(url),
        };
    }

    sealed class FuncStarter(string description, Func<Process?> start) : IGameStarter
    {
        public string Describe(Game game) => description;

        public Process? Start(Game game) => start();
    }
}
