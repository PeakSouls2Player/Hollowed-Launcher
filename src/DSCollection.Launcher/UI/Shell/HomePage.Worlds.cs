using DSCollection.Core.Model;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

// Choose your world: the chosen world keeps its full title, the others ease down to a smaller one and their lines dim,
// so the list reads as one choice and two alternatives. Real font sizes, not a scale, so the column closes up with them.
public partial class HomePage
{
    const float ChosenTitle = 34, OtherTitle = 25;
    const float ChosenLines = 1f, OtherLines = 0.5f;

    readonly Dictionary<Game, Tween> _worldTweens = new();
    readonly Dictionary<Game, float> _worldTitleSize = new();
    bool _worldsSized;

    /// <summary>Called by Highlight: eases every world's title and lines to chosen or not.</summary>
    void SizeWorlds(Game chosen)
    {
        bool instant = !_worldsSized || !IsInsideTree();
        _worldsSized = true;
        foreach (var (game, button) in _worldButtons)
        {
            bool on = game == chosen;
            float to = on ? ChosenTitle : OtherTitle, from = _worldTitleSize.GetValueOrDefault(game, ChosenTitle);
            float lines = on ? ChosenLines : OtherLines;
            var subs = new Control?[] { _realm.GetValueOrDefault(game), _progress.GetValueOrDefault(game) };
            if (_worldTweens.Remove(game, out var running)) running.Kill();
            if (instant)
            {
                SetTitleSize(game, button, to);
                foreach (var s in subs) if (s != null) s.Modulate = new Color(1, 1, 1, lines);
                continue;
            }
            var t = button.CreateTween().SetParallel().SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
            t.TweenMethod(Callable.From<float>(v => SetTitleSize(game, button, v)), from, to, 0.35f);
            foreach (var s in subs) if (s != null) t.TweenProperty(s, "modulate:a", lines, Accessibility.Seconds(0.35f));
            _worldTweens[game] = t;
        }
    }

    void SetTitleSize(Game game, Button button, float size)
    {
        _worldTitleSize[game] = size;
        button.AddThemeFontSizeOverride("font_size", (int)MathF.Round(size));
    }
}
