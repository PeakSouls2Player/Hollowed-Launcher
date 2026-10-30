using DSCollection.Core.Model;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// The lighting mood of the shell's backdrop, so the 3D character is lit like the scene behind it.
/// Key: the warm bonfire light, front-low-left. Rim: the cool light from behind, back-right.
/// </summary>
public sealed record Mood(Game Game, Color KeyColor, Color RimColor, Color AmbientColor, float Energy)
{
    /// <summary>Ash orange key, grey-blue rim: the Kiln and Lothric's ash.</summary>
    public static Mood Ds3 { get; } = new(Game.Ds3, new("ff9a4a"), new("8fa3b8"), new("2a2622"), 1.0f);
    /// <summary>Amber key, teal rim: Majula's sea light.</summary>
    public static Mood Ds2 { get; } = new(Game.Ds2, new("ffb45e"), new("6fb3b0"), new("232723"), 0.95f);
    /// <summary>Deep orange key, pale moon rim: Firelink at night.</summary>
    public static Mood Dsr { get; } = new(Game.Dsr, new("ff7f36"), new("c4cbe0"), new("1f1d22"), 0.9f);

    public static Mood For(Game game) => game switch { Game.Ds2 => Ds2, Game.Dsr => Dsr, _ => Ds3 };
}

/// <summary>The current mood. The shell sets it when the hovered or chosen game changes; views tween to it over about 1 s.</summary>
public static class LauncherMood
{
    public static Mood Current { get; private set; } = Mood.Ds3;

    public static event Action<Mood>? Changed;

    public static void Set(Mood mood)
    {
        if (mood == Current) return;
        Current = mood;
        Changed?.Invoke(mood);
    }

    public static void Set(Game game) => Set(Mood.For(game));
}
