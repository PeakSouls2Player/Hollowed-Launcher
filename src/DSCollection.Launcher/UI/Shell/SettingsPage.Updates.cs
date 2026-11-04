using DSCollection.Core.Update;
using DSCollection.Launcher.Model.Update;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// Settings > Updates: checks the signed feed at start (when allowed), downloads the launcher and mods updates in the
/// background, and installs them only while no game runs. The launcher update restarts the launcher; mods swap in place.
/// Engine: Launcher.Model/Update/UpdateService.cs, docs/research/auto-update.md.
/// </summary>
public partial class SettingsPage
{
    UpdateService? _updates;
    UpdateStatus? _updateStatus;
    Label? _updateText;
    ProgressBar? _updateBar;
    Button? _updateCheck, _updateGet, _updateRollback;
    bool _updateBusy, _updateDownloaded;

    /// <summary>Raised when an update is found (the shell may show a notice on Home): the line to show.</summary>
    public event Action<string>? UpdateFound;

    void UpdatesSection(VBoxContainer column)
    {
        _updates = new UpdateService(_settings, LauncherRoot.CollectionVersion);
        var box = Section(column, "Updates");
        _updateText = Ui.Label("", "ItalicLabel");
        _updateText.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        box.AddChild(_updateText);
        _updateBar = new ProgressBar { MinValue = 0, MaxValue = 1, Step = 0.001, Visible = false, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        box.AddChild(_updateBar);
        var row = Ui.HBox(10);
        _updateCheck = new Button { Text = "Check now", MouseDefaultCursorShape = CursorShape.PointingHand };
        _updateCheck.Pressed += CheckUpdates;
        _updateGet = new Button { Text = "Download", ThemeTypeVariation = "PrimaryButton", Visible = false, MouseDefaultCursorShape = CursorShape.PointingHand };
        _updateGet.Pressed += DownloadOrInstall;
        _updateRollback = new Button { Text = "Roll back mods", Visible = _updates.CanRollBackMods, MouseDefaultCursorShape = CursorShape.PointingHand };
        _updateRollback.Pressed += RollBackMods;
        row.AddChild(_updateGet);
        row.AddChild(_updateCheck);
        row.AddChild(_updateRollback);
        box.AddChild(row);
        Toggle(box, "Check for updates at start", _settings.CheckForUpdates, v => _settings.CheckForUpdates = v,
            "Only checks. Nothing downloads or installs until you press the button, and never while a game is running.");

        string? notice = null;
        try { notice = _updates.Recover(); } catch (Exception e) { notice = e.Message; }
        if (!_updates.Available)
        {
            _updateText.Text = _updates.Feed == null ? "Updates are not set up in this build yet." : "Updates work in the installed launcher only.";
            _updateCheck.Disabled = true;
            return;
        }
        _updateText.Text = notice ?? $"Version {LauncherRoot.CollectionVersion}.";
        if (_settings.CheckForUpdates) CheckUpdates();
    }

    void CheckUpdates()
    {
        if (_updateBusy || _updates == null) return;
        Busy(true, "Checking for updates…");
        var svc = _updates;
        Task.Run(async () =>
        {
            var st = await svc.CheckAsync().ConfigureAwait(false);
            Callable.From(() => ShowUpdates(st)).CallDeferred();
        });
    }

    void ShowUpdates(UpdateStatus st)
    {
        if (!IsInstanceValid(this) || _updateText == null) return;
        Busy(false, null);
        _updateStatus = st;
        _updateDownloaded = false;
        _updateRollback!.Visible = _updates!.CanRollBackMods;
        if (st.Error != null) { _updateText.Text = $"Could not check for updates: {st.Error}"; _updateGet!.Visible = false; return; }
        if (!st.Any) { _updateText.Text = $"Up to date (version {LauncherRoot.CollectionVersion})."; _updateGet!.Visible = false; return; }
        var parts = new List<string>();
        if (st.LauncherPlan is { IsEmpty: false }) parts.Add($"launcher {st.Launcher!.Version}");
        if (st.ModsPlan is { IsEmpty: false }) parts.Add($"mods {st.Mods!.Version}");
        string line = $"Update available: {string.Join(" and ", parts)} ({Mb(st.DownloadBytes)} to download).";
        _updateText.Text = line;
        _updateGet!.Text = "Download";
        _updateGet.Visible = true;
        UpdateFound?.Invoke(line);
    }

    void DownloadOrInstall()
    {
        if (_updateBusy || _updateStatus is not { } st || _updates == null) return;
        if (_updateDownloaded) { Install(st); return; }
        Busy(true, "Downloading the update…");
        _updateBar!.Visible = true;
        _updateBar.Value = 0;
        var svc = _updates;
        var progress = new Progress<UpdateProgress>(p =>
        {
            if (!IsInstanceValid(this)) return;
            _updateBar.Value = p.Fraction;
            if (p.Stage == "download") _updateText!.Text = $"Downloading… {Mb(p.Done)} of {Mb(p.Total)}";
        });
        Task.Run(async () =>
        {
            string? error = null;
            try { await svc.DownloadAsync(st, progress).ConfigureAwait(false); }
            catch (Exception e) { error = e.Message; }
            Callable.From(() => Downloaded(error)).CallDeferred();
        });
    }

    void Downloaded(string? error)
    {
        if (!IsInstanceValid(this) || _updateText == null) return;
        Busy(false, null);
        _updateBar!.Visible = false;
        if (error != null) { _updateText.Text = $"The download stopped: {error} Press Download to continue where it left off."; return; }
        _updateDownloaded = true;
        _updateText.Text = _updateStatus!.LauncherPlan is { IsEmpty: false }
            ? "Downloaded. Install restarts the launcher (about ten seconds)."
            : "Downloaded. Install takes a few seconds.";
        _updateGet!.Text = "Install";
    }

    /// <summary>The launcher is up over a running game: an install that restarts the launcher waits (it would take the overlay away).</summary>
    public bool InGame { get; set; }

    void Install(UpdateStatus st)
    {
        if (InGame && st.LauncherPlan is { IsEmpty: false })
        {
            _updateText!.Text = "Ready to install. It restarts the launcher, so it waits until you are back from the game.";
            return;
        }
        try
        {
            if (st.ModsPlan is { IsEmpty: false })
            {
                if (_updates!.ModsBlocker(st) is { } why && st.LauncherPlan is not { IsEmpty: false }) { _updateText!.Text = why; return; }
                if (_updates.ModsBlocker(st) is null) _updates.InstallMods(st);
            }
            if (st.LauncherPlan is { IsEmpty: false })
            {
                _updates!.InstallLauncherAndRestart();
                GetTree().Quit();
                return;
            }
            _updateText!.Text = $"Mods updated to {st.Mods!.Version}.";
            _updateGet!.Visible = false;
            _updateRollback!.Visible = _updates!.CanRollBackMods;
            GamesChanged?.Invoke();
        }
        catch (Exception e) { _updateText!.Text = $"Not installed: {e.Message}"; }
    }

    void RollBackMods()
    {
        try
        {
            var j = _updates!.RollBack(UpdateFormat.Mods);
            _updateText!.Text = $"Mods are back to {(j.From.Length > 0 ? j.From : "the previous version")}. {j.To} will not be offered again until a newer one is out.";
            _updateRollback!.Visible = false;
            GamesChanged?.Invoke();
        }
        catch (Exception e) { _updateText!.Text = $"Could not roll back: {e.Message}"; }
    }

    void Busy(bool on, string? text)
    {
        _updateBusy = on;
        _updateCheck!.Disabled = on;
        _updateGet!.Disabled = on;
        if (text != null) _updateText!.Text = text;
    }

    static string Mb(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB" : $"{Math.Max(1, bytes >> 20):N0} MB";
}
