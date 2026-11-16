using DSCollection.Core.Maps;

namespace DSCollection.Core.Tests.Maps;

public class MapSolidTests
{
    [Fact]
    public void A_saved_model_reads_back_the_same()
    {
        string dir = Directory.CreateTempSubdirectory("dsc-solid").FullName;
        try
        {
            var solid = new MapSolid([0, 0, 0, 1, 0, 0, 0, 0, 1, 2, 5, 2, 3, 5, 2, 2, 5, 3], [0, 127, 0, 0, 127, 0, 0, 127, 0, 0, -127, 0, 0, -127, 0, 0, -127, 0]);
            string path = Path.Combine(dir, MapSolid.FileFor("m10_01_00_00"));
            solid.Save(path);
            var back = MapSolid.Load(path);
            Assert.NotNull(back);
            Assert.Equal(2, back!.TriangleCount);
            Assert.Equal(solid.Positions, back.Positions);
            Assert.Equal(solid.Normals, back.Normals);
            Assert.Single(Directory.GetFiles(dir)); // no temporary file left behind
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_missing_or_cut_file_is_no_model()
    {
        string dir = Directory.CreateTempSubdirectory("dsc-solid").FullName;
        try
        {
            string path = Path.Combine(dir, "cut.solid1");
            Assert.Null(MapSolid.Load(path));
            new MapSolid(new float[900], new sbyte[900]).Save(path);
            byte[] whole = File.ReadAllBytes(path);
            File.WriteAllBytes(path, whole[..(whole.Length / 2)]);
            Assert.Null(MapSolid.Load(path));
        }
        finally { Directory.Delete(dir, true); }
    }
}
