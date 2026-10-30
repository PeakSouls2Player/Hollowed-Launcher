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
    readonly IReadOnlyList<string> _dataDirs;
    readonly Dictionary<string, TPF?> _archives = new();

    BonfireImages(IReadOnlyList<string> dataDirs) => _dataDirs = dataDirs;

    /// <summary>Reads the bonfire -> image table from a DS3 regulation (Data0.bdt). Null when it cannot be read.</summary>
    public static BonfireImages? LoadDs3(string? regulation, IReadOnlyList<string> dataDirs)
    {
        if (regulation == null || !File.Exists(regulation)) return null;
        var reg = SoulsFormats.Cryptography.RegulationDecryptor.DecryptDS3Regulation(regulation);
        var file = reg.Files.FirstOrDefault(f => f.Name.EndsWith("BonfireWarpParam.param", StringComparison.OrdinalIgnoreCase));
        if (file == null) return null;
        var p = PARAM.Read(file.Bytes);
        var def = new PARAMDEF { ParamType = p.ParamType, Unicode = true, Fields = [] };
        def.Fields.Add(new PARAMDEF.Field(def, PARAMDEF.DefType.dummy8, "raw") { ArrayLength = (int)p.DetectedSize });
        if (p.DetectedSize < 20 || !p.ApplyParamdefCarefully(def)) return null;
        var images = new BonfireImages(dataDirs);
        foreach (var row in p.Rows)
        {
            // Offset 16: the warp menu's picture id (99999 = none).
            int image = BitConverter.ToInt32((byte[])row.Cells[0].Value, 16);
            if (image is >= 10000 and < 20000) images._imageOfBonfire.TryAdd(row.ID, image);
        }
        return images;
    }

    public int? ImageOf(int bonfireRow) => _imageOfBonfire.TryGetValue(bonfireRow, out int id) ? id : null;

    /// <summary>The DDS bytes of a picture, or null when the menu files are not unpacked.</summary>
    public byte[]? Dds(int imageId)
    {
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
