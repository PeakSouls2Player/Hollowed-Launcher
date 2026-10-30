using SoulsFormats;

namespace DSCollection.Launcher.Model.Hubs;

/// <summary>
/// The pictures DS3's own bonfire-warp menu shows for each bonfire, read from the player's install: BonfireWarpParam
/// names an image id per bonfire (10001 = Firelink Shrine) and menu\mapimage\NN.tpf.dcx holds MENU_MapImage_{id}
/// (512 x 256), NN being the id's tens and hundreds digits. Nothing is copied into the repository.
/// </summary>
public sealed class BonfireImages
{
    readonly Dictionary<int, int> _imageOfBonfire = new();
    readonly Dictionary<int, int> _rowOfEntity = new();
    readonly IReadOnlyList<string> _dataDirs;
    readonly Dictionary<string, TPF?> _archives = new();

    readonly bool _ds2;

    BonfireImages(IReadOnlyList<string> dataDirs, bool ds2 = false) { _dataDirs = dataDirs; _ds2 = ds2; }

    /// <summary>
    /// DS2's bonfire-travel pictures: menu\tex\icon\bonfire_list\ic_list_{bonfire:000000000}.tpf, one per bonfire, named by its
    /// MapObjectBonfireParam id (2650 = Fire Keeper's Dwelling, the ids of data/difficulty/bonfires.tsv). Null when no
    /// unpacked DS2 menu folder is found.
    /// </summary>
    public static BonfireImages? LoadDs2(IEnumerable<string> menuDirs)
    {
        var dirs = menuDirs.Select(d => Path.Combine(d, "tex", "icon", "bonfire_list")).Where(Directory.Exists).ToList();
        if (dirs.Count == 0) return null;
        var images = new BonfireImages(dirs, ds2: true);
        foreach (var file in dirs.SelectMany(d => Directory.GetFiles(d, "ic_list_*.tpf")))
            if (int.TryParse(Path.GetFileNameWithoutExtension(file)["ic_list_".Length..], out int id))
                images._imageOfBonfire.TryAdd(id, id);
        return images;
    }

    /// <summary>Reads the bonfire -> image table from a DS3 regulation (Data0.bdt). Null when it cannot be read.</summary>
    public static BonfireImages? LoadDs3(string? regulation, IReadOnlyList<string> dataDirs)
    {
        if (regulation == null || !File.Exists(regulation)) return null;
        var reg = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(regulation);
        var file = reg.Files.FirstOrDefault(f => f.Name.EndsWith("BonfireWarpParam.param", StringComparison.OrdinalIgnoreCase));
        if (file == null) return null;
        var p = PARAM.Read(file.Bytes);
        var def = new PARAMDEF { ParamType = p.ParamType, DataVersion = p.ParamdefDataVersion, Unicode = true, Fields = [] };
        def.Fields.Add(new PARAMDEF.Field(def, PARAMDEF.DefType.dummy8, "raw") { ArrayLength = (int)p.DetectedSize });
        if (p.DetectedSize < 20 || !p.ApplyParamdefCarefully(def)) return null;
        var images = new BonfireImages(dataDirs);
        var entities = new Dictionary<int, int>();
        foreach (var row in p.Rows)
        {
            // Offset 16: the warp menu's picture id (99999 = none).
            int image = BitConverter.ToInt32((byte[])row.Cells[0].Value, 16);
            if (image is >= 10000 and < 20000) images._imageOfBonfire.TryAdd(row.ID, image);
            // Offset 4: the bonfire object's entity id (Firelink Shrine 4001950).
            int entity = BitConverter.ToInt32((byte[])row.Cells[0].Value, 4);
            if (entity > 0) images._rowOfEntity.TryAdd(entity, row.ID);
            entities[row.ID] = entity;
        }
        // Firelink Shrine has two rows for one bonfire (0 without a picture, 1 with); a row without one borrows its
        // bonfire's other row's picture.
        foreach (var (row, entity) in entities)
            if (!images._imageOfBonfire.ContainsKey(row)
                && entities.FirstOrDefault(e => e.Value == entity && images._imageOfBonfire.ContainsKey(e.Key)) is { Key: var other, Value: > 0 })
                images._imageOfBonfire[row] = images._imageOfBonfire[other];
        return images;
    }

    /// <summary>
    /// The BonfireWarpParam row of the bonfire a save says the character last rested at. DS3 saves the bonfire's warp
    /// point, which is the bonfire entity id + 1000 (4002950 for Firelink Shrine's 4001950); the entity itself is
    /// accepted too.
    /// </summary>
    public int? RowOfLastBonfire(int saved) =>
        _rowOfEntity.TryGetValue(saved - 1000, out int row) || _rowOfEntity.TryGetValue(saved, out row) ? row : null;

    public int? ImageOf(int bonfireRow) => _imageOfBonfire.TryGetValue(bonfireRow, out int id) ? id : null;

    /// <summary>The DDS bytes of a picture, or null when the menu files are not unpacked.</summary>
    public byte[]? Dds(int imageId)
    {
        if (_ds2)
        {
            string? file = _dataDirs.Select(d => Path.Combine(d, $"ic_list_{imageId:000000000}.tpf")).FirstOrDefault(File.Exists);
            try { return file == null ? null : TPF.Read(file).Textures.FirstOrDefault()?.Bytes; }
            catch (Exception ex) when (ex is IOException or InvalidDataException) { return null; }
        }
        string archive = $"{(imageId / 10) % 100:00}.tpf.dcx";
        lock (_archives)
        {
            if (!_archives.TryGetValue(archive, out var tpf))
            {
                string? path = _dataDirs.Select(d => Path.Combine(d, "menu", "mapimage", archive)).FirstOrDefault(File.Exists);
                try { tpf = path == null ? null : TPF.Read(path); }
                catch (Exception ex) when (ex is IOException or InvalidDataException) { tpf = null; }
                _archives[archive] = tpf;
            }
            return tpf?.Textures.FirstOrDefault(t => t.Name.Equals($"MENU_MapImage_{imageId}", StringComparison.OrdinalIgnoreCase))?.Bytes;
        }
    }
}
