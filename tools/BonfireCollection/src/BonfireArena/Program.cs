namespace BonfireArena;

public static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length == 0) { Console.Error.WriteLine("usage: arena topdown|survey|build ..."); return 2; }
        return args[0] switch
        {
            "topdown" => TopDown.Run(args),
            "survey" => Survey.Run(args),
            "build" => ArenaBuild.Run(args),
            _ => throw new ArgumentException($"unknown command {args[0]}"),
        };
    }
}
