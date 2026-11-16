using Lordran.Tools.Formats.Havok;
using SoulsFormats;
namespace BonfireCollection.Commands;
/// <summary>hktag-dump BND FILEID: generic dump of a DSR tagfile inside a binder (for learning DS1 object physics).</summary>
public static class HkTagDump
{
    public static int Run(string[] args)
    {
        var bnd = BND3.Read(args[1]);
        var f = bnd.Files.First(x => x.ID == int.Parse(args[2]));
        Console.WriteLine(new HkTagfile(f.Bytes).Dump(int.Parse(args.Length > 3 ? args[3] : "4")));
        return 0;
    }
}
