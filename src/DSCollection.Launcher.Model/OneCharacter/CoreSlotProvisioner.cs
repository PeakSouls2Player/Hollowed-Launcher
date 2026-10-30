using DSCollection.Core.Model;
using CoreGames = DSCollection.Core.Games;

namespace DSCollection.Launcher.Model.OneCharacter;

/// <summary>What the launcher must ask the player before a slot can be created (Core's <see cref="CoreGames.ProvisionAsk"/>).</summary>
/// <param name="Ask">The case: ConfirmTemplate (a Yes/No question), CreateFreshCharacter, FreeSlot, StartGameOnce, ReplaceTemplate.</param>
/// <param name="Text">The sentence to show (Core's <see cref="CoreGames.SlotProvisioners.AskText"/>).</param>
/// <param name="CandidateSlot">For ConfirmTemplate: the slot the question names (reader numbering).</param>
/// <param name="CandidateName">For ConfirmTemplate: that slot's character name.</param>
public sealed record ProvisionQuestion(CoreGames.ProvisionAsk Ask, string Text, int? CandidateSlot = null, string? CandidateName = null);

/// <summary>The template a game has, or the question that gets one (<see cref="CoreSlotProvisioner.TemplateStatus"/>).</summary>
public sealed record TemplateStatus(Game Game, string Path, string? StoredId, ProvisionQuestion? Question, string? Problem = null)
{
    public bool Ready => StoredId != null;
}

/// <summary>
/// The launcher's slot provisioner: Core's <see cref="CoreGames.DsrSlotProvisioner"/> and <see cref="CoreGames.Ds2SlotProvisioner"/>
/// (docs/research/provision.md) behind the launcher's <see cref="ISlotProvisioner"/> contract. DS3 is the home game: the
/// player creates the character there, so DS3 is not supported here (Core's DS3 provisioner is for a restore only).
///
/// A slot is cloned from the game's template, kept in <see cref="Templates"/> (&lt;launcher folder&gt;\templates\&lt;game&gt;\
/// slot-template.json). The template is captured once from the player's own save: a fresh, game-written character
/// (Michael: DSR HAVAL, DS2 "test"). That character stays as it is; only its bytes are copied into the new slot, and the
/// writer then writes the master over the copy. Capturing needs the player's yes once (<see cref="ConfirmTemplate"/>, the
/// launcher's Yes/No dialog for <see cref="CoreGames.ProvisionAsk.ConfirmTemplate"/>), unless <see cref="CaptureFromSave"/>
/// says it may be taken without asking.
/// </summary>
public sealed class CoreSlotProvisioner : ISlotProvisioner
{
    /// <param name="templateRoot">The folder that holds one subfolder per game (null: %LOCALAPPDATA%\DSCollection\templates).</param>
    /// <param name="captureFromSave">Whether a game's template may be captured from its save without asking (null: never).</param>
    public CoreSlotProvisioner(string? templateRoot = null, Func<Game, bool>? captureFromSave = null)
    {
        Templates = new CoreGames.SlotTemplateStore(templateRoot);
        CaptureFromSave = captureFromSave ?? (_ => false);
    }

    /// <summary>The template folder &lt;launcher folder&gt;\templates for a launcher folder.</summary>
    public static string TemplateRootFor(string launcherDirectory) => System.IO.Path.Combine(launcherDirectory, "templates");

    public CoreGames.SlotTemplateStore Templates { get; }

    public Func<Game, bool> CaptureFromSave { get; }

    public bool Supports(Game game) => game is Game.Dsr or Game.Ds2;

    public ProvisionResult Provision(ProvisionRequest request)
    {
        if (!Supports(request.Game))
            return ProvisionResult.Refused(CoreGames.SlotProvisioners.AskText(CoreGames.ProvisionAsk.CreateCharacterInDs3, request.Game));
        CoreGames.ProvisionResult r;
        bool capture;
        try { capture = CaptureFromSave(request.Game); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { capture = false; }
        try { r = Templates.Provision(request.Game, request.InputPath, request.OutputPath, capture); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or CoreGames.TemplateRefusedException)
        {
            // The contract says "never throws for a refusal"; Core answers its known cases itself, this is the rest.
            return ProvisionResult.Refused($"the {GameInfo.Of(request.Game).Short} slot could not be created: {ex.GetType().Name}: {ex.Message}");
        }
        var problems = new List<string>(r.Problems);
        ProvisionQuestion? q = null;
        if (r.Ask != CoreGames.ProvisionAsk.None)
        {
            string text = r.AskUser ?? CoreGames.SlotProvisioners.AskText(r.Ask, request.Game, request.InputPath);
            var cand = r.Ask == CoreGames.ProvisionAsk.ConfirmTemplate ? FirstCandidate(request.Game, request.InputPath) : null;
            q = new ProvisionQuestion(r.Ask, text, cand?.Slot, cand?.Name);
            problems.Insert(0, text);
        }
        if (r.Ok && r.Slot is not int) { problems.Add("Core's provisioner reported success without a slot"); return ProvisionResult.Refused([.. problems]) with { Question = q }; }
        return new ProvisionResult(r.Ok, r.Slot ?? -1, r.ChangedEntries, r.TemplateId, r.Checks, r.Warnings, problems) { Question = q };
    }

    /// <summary>Whether <paramref name="game"/> has a stored template, and otherwise what to ask (read only; nothing is stored).</summary>
    public TemplateStatus TemplateStatus(Game game, string? savePath)
    {
        string path = Templates.PathFor(game);
        if (!Supports(game))
            return new(game, path, null, new(CoreGames.ProvisionAsk.CreateCharacterInDs3, CoreGames.SlotProvisioners.AskText(CoreGames.ProvisionAsk.CreateCharacterInDs3, game)));
        try
        {
            if (Templates.Load(game) is { } t)
            {
                t.Validate();
                return new(game, path, t.Id, null);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return new(game, path, null, new(CoreGames.ProvisionAsk.ReplaceTemplate, CoreGames.SlotProvisioners.AskText(CoreGames.ProvisionAsk.ReplaceTemplate, game, savePath)), ex.Message);
        }
        if (savePath == null || !File.Exists(savePath))
            return new(game, path, null, new(CoreGames.ProvisionAsk.StartGameOnce, CoreGames.SlotProvisioners.AskText(CoreGames.ProvisionAsk.StartGameOnce, game, savePath)));
        CoreGames.TemplateCandidate? cand;
        try { cand = FirstCandidate(game, savePath, rethrow: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or IndexOutOfRangeException)
        {
            return new(game, path, null, new(CoreGames.ProvisionAsk.StartGameOnce, CoreGames.SlotProvisioners.AskText(CoreGames.ProvisionAsk.StartGameOnce, game, savePath)), ex.Message);
        }
        return cand == null
            ? new(game, path, null, new(CoreGames.ProvisionAsk.CreateFreshCharacter, CoreGames.SlotProvisioners.AskText(CoreGames.ProvisionAsk.CreateFreshCharacter, game, savePath)))
            : new(game, path, null, new(CoreGames.ProvisionAsk.ConfirmTemplate, CoreGames.SlotProvisioners.AskText(CoreGames.ProvisionAsk.ConfirmTemplate, game, savePath, cand), cand.Slot, cand.Name));
    }

    /// <summary>
    /// The player said yes to the ConfirmTemplate question: captures <paramref name="slot"/> (null: the slot the question named,
    /// the save's first usable fresh character) of <paramref name="savePath"/> as the game's template and stores it. The save
    /// is only read. Returns the stored template's id, or the reason it was refused.
    /// </summary>
    public (bool Ok, string Message) ConfirmTemplate(Game game, string savePath, int? slot = null)
    {
        if (!Supports(game)) return (false, CoreGames.SlotProvisioners.AskText(CoreGames.ProvisionAsk.CreateCharacterInDs3, game));
        try
        {
            var prov = CoreGames.SlotProvisioners.For(game);
            var cands = prov.FindTemplates(savePath);
            var cand = slot is int s ? cands.FirstOrDefault(c => c.Slot == s) : cands.FirstOrDefault(c => c.Usable);
            if (cand == null)
                return (false, slot is int s2 ? $"{GameInfo.Of(game).Short} slot {s2} of {System.IO.Path.GetFileName(savePath)} holds no character"
                    : CoreGames.SlotProvisioners.AskText(CoreGames.ProvisionAsk.CreateFreshCharacter, game, savePath));
            if (!cand.Usable) return (false, $"{cand}: it is not a fresh character, so it cannot be the starting point");
            var t = prov.Capture(savePath, cand.Slot);
            Templates.Store(t);
            return (true, $"stored {t.Id} as the {GameInfo.Of(game).Short} starting point ({Templates.PathFor(game)}); slot {cand.Slot} '{cand.Name}' itself stays as it is");
        }
        catch (CoreGames.TemplateRefusedException ex) { return (false, ex.Message); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or IndexOutOfRangeException)
        { return (false, $"{savePath} could not be read or the template could not be stored: {ex.Message}"); }
    }

    static CoreGames.TemplateCandidate? FirstCandidate(Game game, string savePath, bool rethrow = false)
    {
        try { return CoreGames.SlotProvisioners.For(game).FindTemplates(savePath).FirstOrDefault(c => c.Usable); }
        catch (Exception ex) when (!rethrow && ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or IndexOutOfRangeException) { return null; }
    }
}
