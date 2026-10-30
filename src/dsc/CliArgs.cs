namespace DSCollection.Cli;

/// <summary>A command-line problem with the exit code dsc returns for it.</summary>
public sealed class CliException(int exitCode, string message) : Exception(message)
{
    public int ExitCode { get; } = exitCode;
}

/// <summary>Exit codes of the writing commands (dsc import / write / migrate). <c>dsc show</c> keeps its own (0-4).</summary>
public static class ExitCodes
{
    public const int Ok = 0;
    public const int Usage = 1;
    public const int NotFound = 2;
    public const int CannotOpen = 3;
    public const int NoSuchSlot = 4;
    /// <summary>The import, plan or writer refused (Problems were printed); nothing was written, or the writer kept a .rejected file.</summary>
    public const int Refused = 5;
    /// <summary>An output path is an input, or already exists without --force.</summary>
    public const int OutputConflict = 6;
    /// <summary>The written file failed dsc's own self-check; it was moved to &lt;out&gt;.rejected.</summary>
    public const int SelfCheckFailed = 7;
}

/// <summary>Minimal parser: positional arguments plus <c>--name value</c> and <c>--flag</c> options from a fixed list.</summary>
public sealed class CliArgs
{
    readonly Dictionary<string, string> _values = new();
    readonly HashSet<string> _flags = new();
    public List<string> Positional { get; } = [];

    public static CliArgs Parse(IReadOnlyList<string> args, int start, IReadOnlySet<string> valueOptions, IReadOnlySet<string> flagOptions)
    {
        var r = new CliArgs();
        for (int i = start; i < args.Count; i++)
        {
            string a = args[i];
            if (valueOptions.Contains(a))
            {
                if (i + 1 >= args.Count) throw new CliException(ExitCodes.Usage, $"{a} needs a value");
                if (r._values.ContainsKey(a)) throw new CliException(ExitCodes.Usage, $"{a} given twice");
                r._values[a] = args[++i];
            }
            else if (flagOptions.Contains(a)) r._flags.Add(a);
            else if (a.StartsWith("--")) throw new CliException(ExitCodes.Usage, $"unknown option {a}");
            else r.Positional.Add(a);
        }
        return r;
    }

    public string? Value(string name) => _values.GetValueOrDefault(name);
    public bool Flag(string name) => _flags.Contains(name);

    public string Required(string name, string what) =>
        Value(name) ?? throw new CliException(ExitCodes.Usage, $"{name} <{what}> is required");

    public int? Int(string name)
    {
        if (Value(name) is not { } v) return null;
        return int.TryParse(v, out int n) ? n : throw new CliException(ExitCodes.Usage, $"{name} must be a whole number, not '{v}'");
    }

    public int RequiredInt(string name) => Int(name) ?? throw new CliException(ExitCodes.Usage, $"{name} <N> is required");
}
