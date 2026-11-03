using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Models;

/// <summary>A Codex page's phantom look: its kind (red, white, mad, abyss, dragon ...), rim and body colours.</summary>
public sealed record CodexPhantom(Game Game, string Title, string Kind, Rgb Rim, Rgb Tint);

/// <summary>
/// data/codex/phantoms.tsv: the Codex characters met in game as phantoms (invaders, summons, mad and abyss spirits),
/// with their glow colours from each game's own phantom params.
/// </summary>
public sealed class CodexPhantoms
{
    readonly Dictionary<(Game, string), CodexPhantom> _rows = new();

    public CodexPhantoms(string? path)
    {
        if (path == null || !File.Exists(path)) return;
        foreach (var line in File.ReadLines(path))
        {
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith("game\t")) continue;
            var f = line.Split('\t');
            if (f.Length < 5 || Parse(f[0]) is not { } game || Colour(f[3]) is not { } rim || Colour(f[4]) is not { } tint) continue;
            _rows.TryAdd((game, CodexModels.Key(f[1])), new CodexPhantom(game, f[1], f[2].Trim(), rim, tint));
        }
    }

    /// <summary>The page's phantom look, or null when the character is not met as a phantom.</summary>
    public CodexPhantom? Find(string title, Game game) => _rows.GetValueOrDefault((game, CodexModels.Key(title)));

    public int Count => _rows.Count;

    static Game? Parse(string g) => g.Trim() switch { "dsr" => Game.Dsr, "ds2" => Game.Ds2, "ds3" => Game.Ds3, _ => null };

    static Rgb? Colour(string s)
    {
        var p = s.Split(',');
        return p.Length == 3 && byte.TryParse(p[0], out var r) && byte.TryParse(p[1], out var g) && byte.TryParse(p[2], out var b) ? new Rgb(r, g, b) : null;
    }
}
