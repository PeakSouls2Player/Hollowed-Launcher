using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Core.Saves;
using DSCollection.Launcher.Model.Launch;

namespace DSCollection.Launcher.Model.Inventory;

/// <summary>
/// The items the player starred (Michael 2026-12-01: favorite any item, weapons, armor and the rest). Kept with the shared
/// character in character.json (<see cref="LauncherCharacter.Favorites"/>), so a star follows the item into every world:
/// the key is the item's catalog key (the same in DSR, DS2 and DS3), or for an item the catalog does not know its own
/// game's id. A toggle changes only that list, under the store's lock (as a box move does); nothing reaches a save.
/// </summary>
public sealed class ItemFavorites(CharacterStore store, ItemCatalog? catalog = null)
{
    ItemCatalog? Catalog => catalog ?? ItemCatalog.Default;
    HashSet<string> _keys = new(StringComparer.Ordinal);
    bool _loaded;

    /// <summary>Fires after a toggle saved (or a reload found a different list).</summary>
    public event Action? Changed;

    /// <summary>Why the last toggle could not be saved, or null.</summary>
    public string? Problem { get; private set; }

    public IReadOnlyCollection<string> Keys { get { EnsureLoaded(); return _keys; } }

    /// <summary>Reads the list from character.json again (another page or the overlay may have changed it).</summary>
    public void Reload()
    {
        var before = _keys;
        _keys = new HashSet<string>(ReadKeys(), StringComparer.Ordinal);
        _loaded = true;
        if (!before.SetEquals(_keys)) Changed?.Invoke();
    }

    void EnsureLoaded()
    {
        if (_loaded) return;
        _keys = new HashSet<string>(ReadKeys(), StringComparer.Ordinal);
        _loaded = true;
    }

    IEnumerable<string> ReadKeys()
    {
        try { return store.Load()?.Favorites ?? []; }
        catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException or IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>The key a star is kept under: the catalog key, else "game:family:base id".</summary>
    public string KeyOf(Game game, InventoryItem item, CatalogItem? known = null)
    {
        var c = known ?? Catalog?.Find(game, item)?.Item;
        if (c != null) return c.Key;
        int baseId = item.Category switch
        {
            ItemCategory.Weapon or ItemCategory.Ammo when game == Game.Dsr => item.Id - item.Id % 100,
            ItemCategory.Weapon or ItemCategory.Ammo when game == Game.Ds3 => item.Id - item.Id % 10000,
            ItemCategory.Armor when game == Game.Dsr => item.Id - item.Id % 100,
            _ => item.Id,
        };
        string family = item.Category switch
        {
            ItemCategory.Weapon or ItemCategory.Ammo => "weapon",
            ItemCategory.Armor => "armor",
            ItemCategory.Ring => "ring",
            _ => "goods",
        };
        return $"{GameNames.Short(game).ToLowerInvariant()}:{family}:{baseId}";
    }

    public string KeyOf(OwnedItem item) => KeyOf(item.HeldIn, item.Item, item.Catalog);

    public bool Contains(string key) { EnsureLoaded(); return _keys.Contains(key); }

    public bool IsFavorite(OwnedItem item) => Contains(KeyOf(item));

    public bool IsFavorite(Game game, InventoryItem item) => Contains(KeyOf(game, item));

    /// <summary>Stars or unstars <paramref name="key"/>; true when saved. Without a shared character there is nowhere to keep it.</summary>
    public bool Set(string key, bool on)
    {
        EnsureLoaded();
        try
        {
            using var held = store.Exclusive();
            var master = store.Load();
            if (master == null) { Problem = "Create your shared character on Home first: favorites are kept with it."; return false; }
            var list = master.Favorites ?? [];
            bool had = list.Contains(key);
            if (had == on) { _keys = new HashSet<string>(list, StringComparer.Ordinal); Problem = null; return true; }
            if (on) list.Add(key); else list.RemoveAll(k => k == key);
            master.Favorites = list.Count > 0 ? list : null;
            store.Save(master);
            _keys = new HashSet<string>(list, StringComparer.Ordinal);
            Problem = null;
        }
        catch (TimeoutException ex) { Problem = ex.Message; return false; }
        catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException or IOException or UnauthorizedAccessException)
        { Problem = $"The favorite could not be saved ({ex.Message})."; return false; }
        Changed?.Invoke();
        return true;
    }

    public bool Toggle(string key) => Set(key, !Contains(key));
}
