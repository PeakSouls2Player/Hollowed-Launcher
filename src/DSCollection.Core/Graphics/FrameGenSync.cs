using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using DSCollection.Core.Model;

namespace DSCollection.Core.Graphics;

/// <summary>What the launcher asks the elevated FrameGen task for, in %LocalAppData%\DSCollection\framegen-request.json.</summary>
public sealed record FrameGenRequest(string? Game, string? Action, string? Nonce);

/// <summary>The task's answer in framegen-result.json: the request's nonce, and the profile's values read back afterwards
/// (<see cref="EnableId"/> is the first of <see cref="FrameGen.Candidates"/> the profile has a value for).</summary>
public sealed record FrameGenResult(string Nonce, bool Ok, string Message, string? Profile = null, uint? Enable = null, uint? Apis = null, uint? EnableId = null);

[JsonSerializable(typeof(List<FrameGen.Entry>), TypeInfoPropertyName = "ListEntry")]
[JsonSerializable(typeof(FrameGenRequest))]
[JsonSerializable(typeof(FrameGenResult))]
[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
internal sealed partial class FrameGenJson : JsonSerializerContext;

/// <summary>
/// The elevated side of frame gen (dsc-framegen.exe sync, run by the "DSCollection FrameGen" task): reads one request,
/// does it with <see cref="FrameGen"/>, writes the result. The request file is user-writable, so it only picks one of the
/// three games and apply or restore; paths, profiles and setting ids never come from it.
/// </summary>
public static class FrameGenSync
{
    public const string RequestFile = "framegen-request.json", ResultFile = "framegen-result.json";
    const int MaxRequestBytes = 4096;

    /// <summary>The request, or null with <paramref name="error"/> saying why it is refused.</summary>
    public static (Game Game, bool Apply, string Nonce)? Parse(string json, out string error)
    {
        FrameGenRequest? r;
        try { r = JsonSerializer.Deserialize(json, FrameGenJson.Default.FrameGenRequest); }
        catch (JsonException) { error = "request is not valid JSON"; return null; }
        error = "";
        if (r?.Nonce is not string nonce || !Regex.IsMatch(nonce, "^[A-Za-z0-9-]{8,64}$")) error = "nonce missing or not 8-64 letters, digits and dashes";
        else if (r.Game switch { "dsr" => Game.Dsr, "ds2" => Game.Ds2, "ds3" => Game.Ds3, _ => (Game?)null } is not Game game) error = "game must be dsr, ds2 or ds3";
        else if (r.Action is not ("apply" or "restore")) error = "action must be apply or restore";
        else return (game, r.Action == "apply", nonce);
        return null;
    }

    /// <summary>Handles the request in <paramref name="directory"/> (default %LocalAppData%\DSCollection) and writes the result next to it.</summary>
    public static FrameGenResult Run(string? directory = null, Func<IDrsSession?>? open = null)
    {
        directory ??= FrameGen.DefaultDirectory;
        open ??= NvDrs.Open;
        string request = Path.Combine(directory, RequestFile);
        if (FrameGenFiles.IsLink(directory) || FrameGenFiles.IsLink(request))
            return new FrameGenResult("", false, "the DSCollection folder or request file is a link; refused"); // nothing written through it
        string json;
        try
        {
            using (var f = new FileStream(request, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (f.Length > MaxRequestBytes) return Write(directory, new FrameGenResult("", false, "request too large"));
                json = new StreamReader(f, Encoding.UTF8).ReadToEnd();
            }
            File.Delete(request);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Write(directory, new FrameGenResult("", false, $"no request ({ex.GetType().Name})"));
        }
        if (Parse(json, out string error) is not var (game, apply, nonce)) return Write(directory, new FrameGenResult("", false, error));

        string restorePath = Path.Combine(directory, Path.GetFileName(FrameGen.DefaultRestorePath));
        bool ok;
        string message;
        if (apply)
        {
            var token = FrameGen.ApplyForBoot(game, true, open, restorePath);
            (ok, message) = (token.Applied, token.Message);
        }
        else
        {
            message = FrameGen.RestoreToken(game, open, restorePath).Restore();
            ok = !message.Contains("failed") && !message.Contains("did not save") && !message.Contains("no NVIDIA driver");
        }
        using var drs = open();
        string? profile = drs?.FindAppProfile(FrameGen.ExeOf(game));
        var enable = profile == null ? default : FrameGen.Candidates
            .Select(c => (Id: c.EnableId, drs!.Get(profile, c.EnableId)?.Value)).FirstOrDefault(v => v.Value != null);
        var result = new FrameGenResult(nonce, ok, message, profile, enable.Value,
            profile == null ? null : drs!.Get(profile, FrameGen.SmoothMotionApis)?.Value, enable.Value == null ? null : enable.Id);
        return Write(directory, result);
    }

    static FrameGenResult Write(string directory, FrameGenResult result)
    {
        try { FrameGenFiles.WriteAtomic(Path.Combine(directory, ResultFile), JsonSerializer.Serialize(result, FrameGenJson.Default.FrameGenResult)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return result with { Ok = false, Message = $"{result.Message}; result not written: {ex.Message}" }; }
        return result;
    }

    public static string RequestJson(Game game, bool apply, string nonce) => JsonSerializer.Serialize(
        new FrameGenRequest(game switch { Game.Dsr => "dsr", Game.Ds2 => "ds2", _ => "ds3" }, apply ? "apply" : "restore", nonce),
        FrameGenJson.Default.FrameGenRequest);

    public static FrameGenResult? ReadResult(string directory)
    {
        string path = Path.Combine(directory, ResultFile);
        try { return File.Exists(path) ? JsonSerializer.Deserialize(File.ReadAllText(path), FrameGenJson.Default.FrameGenResult) : null; }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }
}

/// <summary>File handling that stays safe when an elevated process works in a user-writable folder.</summary>
static class FrameGenFiles
{
    public static bool IsLink(string path)
    {
        try { return (File.Exists(path) || Directory.Exists(path)) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }

    /// <summary>
    /// Writes a new file under a random name and renames it over <paramref name="path"/>: a link left at
    /// <paramref name="path"/> is replaced, never written through.
    /// </summary>
    public static void WriteAtomic(string path, string text)
    {
        string dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        if (IsLink(dir)) throw new IOException($"{dir} is a link");
        string tmp = Path.Combine(dir, $"{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        using (var f = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write))
        using (var w = new StreamWriter(f, new UTF8Encoding(false)))
            w.Write(text);
        File.Move(tmp, path, true);
    }
}
