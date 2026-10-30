using DSCollection.Core.Model;
using CoreGames = DSCollection.Core.Games;

namespace DSCollection.Launcher.Model.OneCharacter;

/// <summary>What the launcher must ask the player before a slot can be created (Core's <see cref="CoreGames.ProvisionAsk"/>).</summary>
/// <param name="Ask">The case: ConfirmTemplate (a Yes/No question), CreateFreshCharacter, FreeSlot, StartGameOnce, ReplaceTemplate.</param>
/// <param name="Text">The sentence to show (Core's <see cref="CoreGames.SlotProvisioners.AskText"/>).</param>
/// <param name="CandidateSlot">For ConfirmTemplate: the slot the question names (reader numbering).</param>
/// <param name="CandidateName">For ConfirmTemplate: that slot's character name.</param>
public sealed record ProvisionQuestion(CoreGames.ProvisionAsk Ask, string Text, int? CandidateSlot = null, string? CandidateName = null);

/// <summary>Which fresh character the template auto-confirm (round 6, <see cref="CoreSlotProvisioner.AutoConfirm"/>) may take
/// from the player's own save without asking.</summary>
public enum TemplateAutoConfirm
{
    /// <summary>Never: the ConfirmTemplate question is asked (the behaviour before round 6).</summary>
    Off,
    /// <summary>Only when the save holds exactly one usable fresh character; several or none: the question (the decided default).</summary>
    OnlyFreshCharacter,
    /// <summary>The youngest usable fresh character, also when there are several (the one the question would name). Not the default.</summary>
    YoungestFreshCharacter,
}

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
/// says it may be taken without asking, or <see cref="AutoConfirm"/> answers it (round 6).
///
/// Auto-confirm (round 6; Michael never manages saves, and the Godot launcher has no Yes/No for the question, so a first
/// DSR or DS2 launch just failed): with <see cref="AutoConfirm"/> set, no template stored, and <see cref="AutoConfirm"/>
/// saying the save being provisioned is the player's own save of that game, the template is taken without asking when
/// that save holds EXACTLY ONE usable fresh character (what <c>dsc character template --accept</c> stores;
/// <see cref="AutoConfirmChoice"/> <see cref="TemplateAutoConfirm.YoungestFreshCharacter"/> also takes the youngest of several). The choice is
/// written into the template file's notes, into the provisioner's checks, and into <see cref="ProvisionResult.TemplateId"/>,
/// which <see cref="Launch.SaveWriteStep"/> puts in its report notes ("created a DSR slot ... from ...") and in the sync
/// record (the provisioning record). Several fresh characters, none, a damaged stored template, or another save: the
/// question as before. <see cref="AutoConfirm"/> null (the default here) or <see cref="TemplateAutoConfirm.Off"/> turns it
/// off; <see cref="LauncherWiring.Install"/> turns it on unless told not to. Observed on Michael's saves (data/saves): DS2
/// DS2SOFS0000.sl2 has one fresh character ("test", slot 3), DSR DRAKS0005.sl2 has two (HAVAL slot 5, Achilles slot 2).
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

    /// <summary>
    /// Whether the ConfirmTemplate question may be answered without asking for this game and save: true only for the player's
    /// own save of that game (<see cref="LauncherWiring.OwnSaveOf"/>). Null: never (the question is asked). Read on every
    /// <see cref="Provision"/>; an exception counts as "no".
    /// </summary>
    public Func<Game, string, bool>? AutoConfirm { get; set; }

    /// <summary>Which fresh character auto-confirm may take (default <see cref="TemplateAutoConfirm.OnlyFreshCharacter"/>: only
    /// when it is the only one; <see cref="TemplateAutoConfirm.Off"/> turns auto-confirm off like a null <see cref="AutoConfirm"/>).</summary>
    public TemplateAutoConfirm AutoConfirmChoice { get; set; } = TemplateAutoConfirm.OnlyFreshCharacter;

    /// <summary>What the last <see cref="Provision"/> did about auto-confirm (the template chosen, or why the question stays); null when it did not apply.</summary>
    public string? LastAutoConfirm { get; private set; }

    public bool Supports(Game game) => game is Game.Dsr or Game.Ds2;

    public ProvisionResult Provision(ProvisionRequest request)
    {
        if (!Supports(request.Game))
            return ProvisionResult.Refused(CoreGames.SlotProvisioners.AskText(CoreGames.ProvisionAsk.CreateCharacterInDs3, request.Game));
        CoreGames.ProvisionResult r;
        bool capture;
        try { capture = CaptureFromSave(request.Game); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { capture = false; }
        var auto = capture ? null : TryAutoConfirm(request.Game, request.InputPath);
        LastAutoConfirm = auto?.Message;
        try { r = Templates.Provision(request.Game, request.InputPath, request.OutputPath, capture); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or CoreGames.TemplateRefusedException)
        {
            // The contract says "never throws for a refusal"; Core answers its known cases itself, this is the rest.
            return ProvisionResult.Refused($"the {GameInfo.Of(request.Game).Short} slot could not be created: {ex.GetType().Name}: {ex.Message}");
        }
        var problems = new List<string>(r.Problems);
        var checks = new List<string>(r.Checks);
        ProvisionQuestion? q = null;
        if (r.Ask != CoreGames.ProvisionAsk.None)
        {
            string text = r.AskUser ?? CoreGames.SlotProvisioners.AskText(r.Ask, request.Game, request.InputPath);
            var cand = r.Ask == CoreGames.ProvisionAsk.ConfirmTemplate ? FirstCandidate(request.Game, request.InputPath) : null;
            // The launcher shows only this text (it has no Yes button): a Yes/No question also says why it was not answered
            // automatically (several fresh characters, another save) and how to answer it.
            if (r.Ask == CoreGames.ProvisionAsk.ConfirmTemplate) text = HowToAnswer(text, request.Game, request.InputPath, auto);
            q = new ProvisionQuestion(r.Ask, text, cand?.Slot, cand?.Name);
            problems.Insert(0, text);
            // Why the question was not answered automatically, when that was not a Yes/No question (it is in the text then).
            if (auto is { Chosen: false } a && r.Ask != CoreGames.ProvisionAsk.ConfirmTemplate) problems.Insert(1, a.Message);
        }
        string? templateId = r.TemplateId;
        if (auto is { Chosen: true } chosen)
        {
            checks.Insert(0, $"template: {chosen.Message}");
            if (r.Ok && templateId != null) templateId = $"{templateId} ({chosen.Short})";
        }
        if (r.Ok && r.Slot is not int) { problems.Add("Core's provisioner reported success without a slot"); return ProvisionResult.Refused([.. problems]) with { Question = q }; }
        return new ProvisionResult(r.Ok, r.Slot ?? -1, r.ChangedEntries, templateId, checks, r.Warnings, problems) { Question = q };
    }

    /// <summary>What <see cref="TryAutoConfirm"/> did: <see cref="Chosen"/> true when it stored a template (then
    /// <see cref="Short"/> is the line for the template id); false with the reason the question stays.</summary>
    public sealed record AutoConfirmResult(bool Chosen, string Message, string Short = "", bool Several = false);

    const string NotChosen = "the starting point is not chosen automatically: ";

    /// <summary>
    /// The ConfirmTemplate question as the launcher shows it: Core's question, then why the launcher did not answer it
    /// itself (<paramref name="auto"/> declined: several fresh characters, or not the player's own save), then how to answer
    /// it: <c>dsc character template --accept</c> for this save, or (several fresh characters) keeping only one in the
    /// game's load menu.
    /// </summary>
    static string HowToAnswer(string question, Game game, string savePath, AutoConfirmResult? auto)
    {
        string gs = GameInfo.Of(game).Short;
        string why = auto is { Chosen: false } a
            ? $" It was not answered automatically: {(a.Message.StartsWith(NotChosen, StringComparison.Ordinal) ? a.Message[NotChosen.Length..] : a.Message)}."
            : "";
        string accept = $"dsc character template --game {gs.ToLowerInvariant()} --save \"{savePath}\" --accept";
        string or = auto is { Chosen: false, Several: true }
            ? $" (add --slot N to take another of them), or delete all but one fresh {gs} character in {gs}'s load menu"
            : "";
        return $"{question}{why} To answer yes, run {accept}{or}; then start again.";
    }

    /// <summary>
    /// Answers the ConfirmTemplate question without asking, when it may (see the class summary): no template stored for
    /// <paramref name="game"/>, <see cref="AutoConfirm"/> says <paramref name="savePath"/> is the player's own save of that
    /// game, and that save holds exactly one usable fresh character. Then captures that slot (the save is only read; the
    /// character stays as it is), notes the choice in the template and stores it. Null when it does not apply at all
    /// (auto-confirm off, a template stored or damaged, no save, a save that does not read, no fresh character: Core's
    /// own question or refusal follows); otherwise the result says what was chosen or why the question stays.
    /// </summary>
    public AutoConfirmResult? TryAutoConfirm(Game game, string savePath)
    {
        if (AutoConfirm is not { } policy || AutoConfirmChoice == TemplateAutoConfirm.Off || !Supports(game)) return null;
        string gs = GameInfo.Of(game).Short, file = System.IO.Path.GetFileName(savePath);
        try
        {
            if (File.Exists(Templates.PathFor(game))) return null;   // stored (Core uses it) or damaged (Core asks ReplaceTemplate)
            if (!File.Exists(savePath)) return null;                  // Core: StartGameOnce
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
        bool own;
        try { own = policy(game, savePath); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { own = false; }
        if (!own)
            return new(false, $"the starting point is not chosen automatically: {savePath} is not the {gs} save the launcher found as yours");
        IReadOnlyList<CoreGames.TemplateCandidate> cands;
        var prov = CoreGames.SlotProvisioners.For(game);
        try { cands = prov.FindTemplates(savePath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or IndexOutOfRangeException or EndOfStreamException)
        { return null; }                                              // Core: StartGameOnce
        var usable = cands.Where(c => c.Usable).ToList();
        if (usable.Count == 0) return null;                           // Core: CreateFreshCharacter
        string list = string.Join(", ", usable.Select(c => $"slot {Core.Saves.SaveSlots.MenuPosition(game, c.Slot)} '{c.Name}'"));
        if (usable.Count > 1 && AutoConfirmChoice != TemplateAutoConfirm.YoungestFreshCharacter)
            return new(false, $"{NotChosen}{file} holds {usable.Count} fresh {gs} characters " +
                $"({list}), and the launcher does not choose between them", Several: true);
        // Core's order: the youngest usable first (the one Core's question names and its capture-from-save takes).
        var cand = usable[0];
        int menu = Core.Saves.SaveSlots.MenuPosition(game, cand.Slot);
        string which = usable.Count == 1 ? $"the only fresh {gs} character" : $"the youngest of {usable.Count} fresh {gs} characters ({list})";
        try
        {
            var t = prov.Capture(savePath, cand.Slot);
            string why = $"chosen automatically on {DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC: slot {menu} '{cand.Name}', {which} of {savePath}";
            t = t with { Notes = [.. t.Notes, why] };
            Templates.Store(t);
            return new(true,
                $"starting point chosen automatically: {gs} slot {menu} '{cand.Name}' of {file}, {which} in that save " +
                $"(it stays as it is); stored as {t.Id} in {Templates.PathFor(game)}",
                $"chosen automatically: slot {menu} '{cand.Name}', {which} of {file}");
        }
        catch (CoreGames.TemplateRefusedException ex) { return new(false, $"the starting point is not chosen automatically: {ex.Message}"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or IndexOutOfRangeException or EndOfStreamException)
        { return new(false, $"the starting point is not chosen automatically: {gs} slot {menu} of {file} could not be captured or stored ({ex.Message})"); }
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
