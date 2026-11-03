using DSCollection.Core.Model;

namespace DSCollection.Launcher.Model.Models;

public sealed partial class BossModels
{
    /// <summary>
    /// An NPC seated as the game seats it (data/codex/seats.tsv): the chr in its sitting pose (this instance's pose tables,
    /// data/ref/poses/seats first) with <paramref name="seat"/> already placed in the NPC's root space
    /// (<see cref="CodexSeat.Place"/>), as one part standing on Y = 0 and centred. Null when the chr is missing.
    /// </summary>
    public BossModel? LoadSeated(Game game, string name, string chr, PartModel seat)
    {
        if (LoadChr(game, chr) is not { } part) return null;
        var npc = Posed(game, Textured(Shown(game, part)));
        int offset = npc.Materials.Count;
        var textures = new Dictionary<string, byte[]>(npc.Textures.ToDictionary(t => t.Key, t => t.Value), StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in seat.Textures) textures.TryAdd(k, v);
        var merged = new PartModel
        {
            Name = npc.Name, Meshes = npc.Meshes.Concat(seat.Meshes.Select(m => m with { Material = m.Material + offset })).ToList(),
            Materials = npc.Materials.Concat(seat.Materials).ToList(), Textures = textures, NodeNames = npc.NodeNames, NodeParents = npc.NodeParents,
        };
        var grounded = Grounded(merged, 0, name);
        var (min, max) = Bounds(grounded);
        return new BossModel(grounded, max - min, false);
    }
}
