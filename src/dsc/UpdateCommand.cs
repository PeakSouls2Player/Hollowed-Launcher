using DSCollection.Core.Update;

namespace DSCollection.Cli;

/// <summary><c>dsc update</c>: build releases into a feed folder, and check, apply or roll back an install from one (docs/research/auto-update.md).</summary>
public static class UpdateCommand
{
    public const string Usage = """
          dsc update keygen  --key FILE
          dsc update publish --feed DIR --product launcher|mods --version V --from DIR --key FILE [--channel beta] [--min-launcher V] [--exclude NAME,NAME]
          dsc update check   --feed DIR|URL --product launcher|mods --root DIR [--channel beta] [--installed V] [--pubkey B64]
          dsc update apply   --feed DIR|URL --product launcher|mods --root DIR [--channel beta] [--installed V] [--pubkey B64] [--force]
          dsc update rollback --root DIR
          dsc update status  --root DIR

          keygen    writes a new ECDSA P-256 release key (PEM) and prints its public key for Core/Update/UpdateSignature.cs
          publish   adds a version to a feed folder: manifest, only the new blobs, a new signed channel index. Upload the
                    folder as-is. The launcher is published from the exported folder with --exclude mods; mods from mods\
          check     prints what an update would download and change; changes nothing
          apply     downloads, verifies and swaps (refused while a game runs unless --force); interrupted swaps are undone first
          rollback  returns the root to the version before its last update
          --pubkey  trust this public key instead of the built-in release keys (test feeds)
          Exit codes: 0 ok, 1 usage, 5 refused or failed.
        """;

    public static int Run(string[] args, TextWriter o, TextWriter e)
    {
        if (args.Length < 2 || args.Skip(1).Any(x => x is "-h" or "--help")) { o.WriteLine("Usage:\n" + Usage); return args.Length < 2 ? ExitCodes.Usage : ExitCodes.Ok; }
        try
        {
            var a = CliArgs.Parse(args, 2,
                new HashSet<string> { "--feed", "--product", "--version", "--from", "--key", "--channel", "--min-launcher", "--root", "--installed", "--pubkey", "--exclude" },
                new HashSet<string> { "--force" });
            string channel = a.Value("--channel") ?? "beta";
            switch (args[1])
            {
                case "keygen":
                {
                    string key = Need(a, "--key");
                    if (File.Exists(key)) throw new CliException(ExitCodes.OutputConflict, $"{key} exists; not overwriting a key");
                    string pem = UpdateSignature.NewPrivateKeyPem();
                    File.WriteAllText(key, pem);
                    o.WriteLine(UpdateSignature.PublicKeyOf(pem));
                    return ExitCodes.Ok;
                }
                case "publish":
                {
                    var pub = new UpdatePublisher(Need(a, "--feed"), channel) { Log = o };
                    pub.Publish(Need(a, "--product"), Need(a, "--version"), Need(a, "--from"), File.ReadAllText(Need(a, "--key")),
                        a.Value("--min-launcher"), a.Value("--exclude")?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                    return ExitCodes.Ok;
                }
                case "check":
                case "apply":
                {
                    using var src = UpdateSource.Open(Need(a, "--feed"));
                    var keys = a.Value("--pubkey") is { } pk ? new[] { pk } : null;
                    var c = new UpdateClient(src, channel, Need(a, "--product"), Need(a, "--root"), keys);
                    var progress = new Progress<UpdateProgress>(p => { if (p.Stage == "download") e.Write($"\r  {p.Done >> 20:N0} / {p.Total >> 20:N0} MB "); });
                    if (args[1] == "check")
                    {
                        var offer = c.CheckAsync(a.Value("--installed")).GetAwaiter().GetResult();
                        if (offer is null) { o.WriteLine("up to date"); return ExitCodes.Ok; }
                        var plan = c.Plan(offer.Manifest);
                        o.WriteLine($"{offer.Product} {plan.FromVersion ?? offer.InstalledVersion ?? "(none)"} -> {offer.Version}: {plan.Changes.Count} files to write ({plan.WriteBytes:N0} bytes), " +
                            $"{plan.Removes.Count} to remove, {plan.DownloadBytes:N0} bytes to download");
                        foreach (var f in plan.Changes.Take(40)) o.WriteLine("  ~ " + f.Path);
                        foreach (var r in plan.Removes.Take(40)) o.WriteLine("  - " + r);
                        return ExitCodes.Ok;
                    }
                    Func<string?> guard = a.Flag("--force") ? () => null : () => UpdateGuard.Blocker();
                    if (guard() is { } why) throw new UpdateException(why);
                    var done = c.UpdateAsync(a.Value("--installed"), guard, progress).GetAwaiter().GetResult();
                    e.WriteLine();
                    o.WriteLine(done is null ? "up to date" : $"{done.Product} is now {done.To.Version} ({done.Changes.Count} files written, {done.Removes.Count} removed)");
                    return ExitCodes.Ok;
                }
                case "rollback":
                {
                    var f = new UpdateFolder(Need(a, "--root"));
                    using var _ = f.Lock();
                    var j = UpdateTransaction.RollBack(f);
                    o.WriteLine($"{j.Product}: back to {(j.From.Length > 0 ? j.From : "the files before the first update")} (from {j.To})");
                    return ExitCodes.Ok;
                }
                case "status":
                {
                    var f = new UpdateFolder(Need(a, "--root"));
                    var rec = f.ReadInstalled();
                    o.WriteLine(rec is null ? "no update recorded" : $"{rec.Manifest.Product} {rec.Manifest.Version}, {rec.Manifest.Files.Count} files");
                    if (File.Exists(f.JournalPath)) o.WriteLine("an interrupted swap is pending recovery");
                    if (UpdateFolder.Read<SwapJournal>(f.LastCommitPath) is { } last) o.WriteLine($"can roll back to {(last.From.Length > 0 ? last.From : "(pre-update files)")}");
                    return ExitCodes.Ok;
                }
                default: throw new CliException(ExitCodes.Usage, $"unknown subcommand '{args[1]}'");
            }
        }
        catch (CliException ex) { e.WriteLine($"dsc update: {ex.Message}"); return ex.ExitCode; }
        catch (Exception ex) when (ex is UpdateException or IOException or UnauthorizedAccessException or HttpRequestException)
        {
            e.WriteLine($"dsc update: {ex.Message}");
            return ExitCodes.Refused;
        }
    }

    static string Need(CliArgs a, string name) => a.Value(name) ?? throw new CliException(ExitCodes.Usage, $"{name} is required");
}
