using System.Security.Cryptography;
using DSCollection.Launcher.Model.Health;
using SoulsFormats;

namespace DSCollection.Launcher.Model.Tests.Health;

/// <summary>
/// Generator of data/ref/ds2-item-types.tsv: every ItemParam id of the Collection's DS2 pack with its
/// ItemTypeParam.itemCateType (byte 24 of the 28-byte row; ItemParam.itemTypeParamId at +64). Ds2SaveWriter writes only ids
/// in this table and files each record in the list its type says. Regenerate when the pack's regulation changes:
/// <c>DSC_REGEN_DS2_TYPES=1 dotnet test tests/DSCollection.Launcher.Model.Tests --filter Ds2ItemTypesTable</c>
/// (optional DSC_DS2_PACK=&lt;pack folder&gt;, default C:\Modding\Ds2Collection\pack).
/// </summary>
public class Ds2ItemTypesTableTests
{
    const string DefaultPack = @"C:\Modding\Ds2Collection\pack";
    const int ItemTypeOffset = 64, CateOffset = 24;

    [Fact]
    public void Regenerate() => Generate();

    static void Generate([System.Runtime.CompilerServices.CallerFilePath] string self = "")
    {
        if (Environment.GetEnvironmentVariable("DSC_REGEN_DS2_TYPES") != "1") return;
        string pack = Environment.GetEnvironmentVariable("DSC_DS2_PACK") ?? DefaultPack;
        string reg = Path.Combine(pack, "title", "enc_regulation.bnd.dcx");
        byte[] file = File.ReadAllBytes(reg);
        byte[] dcx = Ds2RegulationSize.Crypt(file.AsSpan(0, 16), file.AsSpan(32));
        var bnd = BND4.Read(DCX.Decompress(dcx));
        Dictionary<int, byte[]> Rows(string name)
        {
            var f = bnd.Files.Single(x => Path.GetFileName(x.Name).Equals(name, StringComparison.OrdinalIgnoreCase));
            var p = PARAM.Read(f.Bytes);
            var def = new PARAMDEF { ParamType = p.ParamType, DataVersion = p.ParamdefDataVersion, Unicode = true, Fields = [] };
            def.Fields.Add(new PARAMDEF.Field(def, PARAMDEF.DefType.dummy8, "raw") { ArrayLength = (int)p.DetectedSize });
            Assert.True(p.ApplyParamdefCarefully(def), name);
            return p.Rows.ToDictionary(r => r.ID, r => (byte[])r.Cells[0].Value);
        }
        var items = Rows("ItemParam.param");
        var types = Rows("ItemTypeParam.param");
        var lines = new List<string>
        {
            $"# DS2 SotFS ItemParam ids of the Collection's DS2 pack with ItemTypeParam.itemCateType (1 = key item, the key list).",
            $"# Pack {pack}, title\\enc_regulation.bnd.dcx sha256 {Convert.ToHexString(SHA256.HashData(file))}, read {DateTime.UtcNow:yyyy-MM-dd}.",
            "# Ds2SaveWriter writes only ids listed here (anything else is not in this game: it stays in the launcher's DS2 vault) and",
            "# files every record in the list its type says (a key-typed record in the main list crashes the load).",
            "# Regenerate: DSC_REGEN_DS2_TYPES=1 dotnet test tests/DSCollection.Launcher.Model.Tests --filter Ds2ItemTypesTable",
            "ds2_id\tcate",
        };
        int missingType = 0;
        foreach (var (id, row) in items.OrderBy(x => x.Key))
        {
            int typeId = BitConverter.ToInt32(row, ItemTypeOffset);
            if (!types.TryGetValue(typeId, out var t)) { missingType++; continue; }
            lines.Add($"{id}\t{t[CateOffset]}");
        }
        Assert.Equal(0, missingType);
        // this file is tests/DSCollection.Launcher.Model.Tests/Health/: the repo is three folders up
        string outPath = Environment.GetEnvironmentVariable("DSC_DS2_TYPES_OUT") ?? Path.GetFullPath(Path.Combine(Path.GetDirectoryName(self)!, "..", "..", "..", "data", "ref", "ds2-item-types.tsv"));
        File.WriteAllText(outPath, string.Join("\n", lines) + "\n");
    }
}
