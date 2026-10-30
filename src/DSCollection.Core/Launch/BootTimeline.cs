using System.Globalization;
using System.Text;
using DSCollection.Core.Model;

namespace DSCollection.Core.Launch;

/// <summary>
/// Where the time of one boot went, from the moment the game was asked to start to the character standing in the world:
/// start → process seen → boot DLL loaded → STAGE menus → loading → world. Stage times come from the DLL's own log
/// stamps. One line per boot goes to boot-times.tsv next to dscboot.log, so speed changes can be compared run by run.
/// </summary>
public sealed record BootTimeline(Game Game, DateTime Requested)
{
    public DateTime? ProcessStarted { get; init; }
    public DateTime? ProcessSeen { get; init; }
    public DateTime? DllLoaded { get; init; }
    public IReadOnlyDictionary<string, DateTime> Stages { get; init; } = new Dictionary<string, DateTime>();
    public DateTime? Finished { get; init; }
    public string Outcome { get; init; } = "";

    public const string FileName = "boot-times.tsv";

    public const string Header = "when\tgame\toutcome\tto_process_ms\tto_dll_ms\tto_menus_ms\tto_loading_ms\tto_world_ms\ttotal_ms";

    /// <summary>Milliseconds from <see cref="Requested"/> to <paramref name="t"/>, or null.</summary>
    public long? Since(DateTime? t) => t is { } v ? (long)Math.Round((v - Requested).TotalMilliseconds) : null;

    public long? Stage(string name) => Stages.TryGetValue(name, out var t) ? Since(t) : null;

    public string ToTsv()
    {
        static string N(long? v) => v?.ToString(CultureInfo.InvariantCulture) ?? "";
        return string.Join('\t',
            Requested.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), Game, Outcome,
            N(Since(ProcessStarted ?? ProcessSeen)), N(Since(DllLoaded)), N(Stage("menus")), N(Stage("loading")), N(Stage("world")), N(Since(Finished)));
    }

    /// <summary>One line for the launch log, e.g. "Boot timing: process 0.8 s, DLL 1.0 s, menus 1.1 s, loading 8.1 s, world 21.6 s".</summary>
    public string Describe()
    {
        var sb = new StringBuilder("Boot timing:");
        void Add(string what, long? ms)
        {
            if (ms is { } v) sb.Append(' ').Append(what).Append(' ').Append((v / 1000.0).ToString("0.0", CultureInfo.InvariantCulture)).Append(" s,");
        }
        Add("process", Since(ProcessStarted ?? ProcessSeen));
        Add("DLL", Since(DllLoaded));
        Add("menus", Stage("menus"));
        Add("loading", Stage("loading"));
        Add("world", Stage("world"));
        Add("done", Since(Finished));
        return sb.ToString().TrimEnd(',') + $" ({Outcome})";
    }

    /// <summary>Appends this boot to <paramref name="path"/>, with a header when the file is new. Never throws.</summary>
    public void AppendTo(string path)
    {
        try
        {
            bool fresh = !File.Exists(path);
            File.AppendAllText(path, (fresh ? Header + "\r\n" : "") + ToTsv() + "\r\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* timing is best effort */ }
    }
}
