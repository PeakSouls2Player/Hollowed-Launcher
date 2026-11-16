namespace GearPort;

/// <summary>params: names of the loaded DS3 and DS2 params (diagnostics).</summary>
public static class ParamList
{
    public static int Run()
    {
        var ds3 = GameParams.LoadDs3(Program.Paths["ds3-reg"], Program.Paths["smithbox"]);
        var ds2 = GameParams.LoadDs2(Program.Paths["ds2-reg"], Program.Paths["smithbox"]);
        Console.WriteLine("DS3: " + string.Join(" ", ds3.Params.Keys.Order()));
        Console.WriteLine("DS2: " + string.Join(" ", ds2.Params.Keys.Order()));
        return 0;
    }
}
