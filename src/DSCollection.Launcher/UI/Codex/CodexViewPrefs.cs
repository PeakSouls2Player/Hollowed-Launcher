using System.Text.Json;
using Godot;

namespace DSCollection.Launcher.UI.Codex;

/// <summary>
/// The Codex stage's own viewer choices, in codex-view.json beside ui.json: whether phantoms glow (on unless turned off).
/// </summary>
static class CodexViewPrefs
{
    sealed record Prefs(bool PhantomGlow = true);

    static Prefs? _prefs;

    static string FilePath => Path.Combine(DSCollection.Core.Common.AppDataPaths.Root, "codex-view.json");

    static Prefs Current
    {
        get
        {
            if (_prefs != null) return _prefs;
            try { _prefs = File.Exists(FilePath) ? JsonSerializer.Deserialize<Prefs>(File.ReadAllText(FilePath)) : null; }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { GD.PushWarning($"codex-view.json unreadable: {ex.Message}"); }
            return _prefs ??= new Prefs();
        }
    }

    public static bool PhantomGlow
    {
        get => Current.PhantomGlow;
        set
        {
            _prefs = Current with { PhantomGlow = value };
            try { File.WriteAllText(FilePath, JsonSerializer.Serialize(_prefs)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { GD.PushWarning($"Could not save codex-view.json: {ex.Message}"); }
        }
    }
}
