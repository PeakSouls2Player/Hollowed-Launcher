# Slot provisioning: one character, new slots in DSR and DS2 (implementation)

Date: 2026-10-30. Thread: provision (implementation). Research it builds on: [`provision-dsr.md`](provision-dsr.md),
[`provision-ds2.md`](provision-ds2.md), [`provision-ds3.md`](provision-ds3.md). Labels: **observed** (seen in files or runs
here), **source** (another tool's code or docs, named in the research pages), **inferred** (reasoning), **unknown**. Nobody
can run the games here: everything about how a game *reacts* to a provisioned slot is an in-game check (last section).

**Michael's decision (2026-10-30).** There is one character. It is created in DS3, the home game, and the launcher keeps
DSR and DS2 copies of it behind the scenes. He never manages three saves and never creates a character in DSR or DS2.
Before this change every writer refused an empty slot, so a DSR or DS2 copy could only overwrite an existing character.
This page describes the code that closes that gap and the proof on copies of his saves.

## Short answer

- **New code** (Core only; no launcher file changed):
  - `Core/Games/SlotProvisioner.cs`: `ISlotProvisioner`, `SlotTemplate`, `SlotTemplateStore`, `ProvisionResult`,
    `ProvisionAsk`, `SlotWorldState`, `SlotProvisioners.For(game)` and the player-facing sentences
    (`SlotProvisioners.AskText`).
  - `Core/Games/Dsr/DsrSlotProvisioner.cs`, `Ds2/Ds2SlotProvisioner.cs`, `Ds3/Ds3SlotProvisioner.cs`: one per game.
  - `Core/Migration/NewSlotWriter.cs`: puts the master into a new slot. It provisions the slot, plans it with the unchanged
    `Migrator.Plan` and writes it with the unchanged writer. Then it checks the result against the original input.
  - `tests/DSCollection.Core.Tests/Provision/ProvisionTests.cs`: 9 tests; `ProvisionVerifyTests.cs`: 5 more (section 10).
  - The three writers' empty-slot refusal now names the provisioner. Only the message changed.
- **How:** clone a slot that the game itself wrote into an empty slot of a new copy of the save. Then let the writer write
  the master over it as over any throwaway character.
  - DSR and DS2 clone a captured "fresh" template: DSR HAVAL, DS2 "test".
  - DS3 copies any character, for a restore only. DS3 is created by the player.
- **Proof on copies (observed):**
  - All 25 empty slots of the four saves were provisioned and re-read.
  - 94 master runs passed: master into a new slot, read back with no change, written home, and the home file is
    **byte-identical** to the original save in every run.
  - Every other slot stayed byte-identical. Only the expected entries changed.
  - Michael's four saves have the same SHA-256 as before.
- **Refusals:** each refusal names what the launcher must ask the player (`ProvisionResult.Ask` / `AskUser`, section 5).
- **Not checked:** whether the games *load* a cloned slot. That is in-game check 1 for each game (section 8).

## 1. What each provisioner does

All three follow the writers' rules:

- the input is opened read-only and never written, and the output must differ from it;
- each changed entry is re-encrypted with its own IV and gets a new MD5, so no size or offset moves;
- every edit is checked against an allowed byte range before writing;
- the output is written through a temp file;
- the output is re-read from disk and checked;
- a failed check moves the output to `<out>.rejected`.

A provisioner fills only a **never-used** slot. It refuses an occupied slot. DSR and DS3 also never overwrite a slot that
is marked free but still holds data (a deleted character). **DS2 cannot tell the two apart** (verification, observed and
source): its never-created slots 5-10 hold non-zero, uninitialised entry data, and sl2-analyzer says an in-game deletion
clears only the Data List record. So a DS2 character deleted in the game's menu reads as never created, and its leftover
entries are overwritten by the next provision.

### DSR (`DsrSlotProvisioner`, provision-dsr.md E1-E6)

| Step | Where (decrypted entry, length prefix included) | Label |
|---|---|---|
| Empty slot | occupancy byte `USER_DATA010 +0xB4+(n-1)` = 0 **and** entry bytes 4..0x60004 all zero | observed on Michael's slots 6-10. Also on the DSRSave sample's deleted slots 2-7: their entries are zero too, only the menu records are stale (observed here) |
| Entry | `USER_DATA00(n-1)` = the template entry, byte for byte, except the next two rows | observed |
| Serial | entry `+0x16C` = record `+0x188` = max over **all** entries and records + 1. Michael's file: 6. The sample: 0x3A, above its stale 0x35-0x38 and its live 0x39. Meaning unknown | observed values / inferred meaning |
| Save stamp | entry `+0x1A0` = the newest occupied slot's stamp + 1 s | observed (writer's last-played rule) |
| Menu record | 400 bytes at `+0xC4 + 400(n-1)`, aligned (not DSRSave's window, which is 0x14 bytes off) | observed |
| Occupancy | `+0xB4 + (n-1)` = 1 | observed + 3 sources |
| Last-played | `+0x49` = n-1, **only** when all three hold: the input's `+0x49` names the one newest-stamp slot; slots 1..n-1 are all occupied; n is the next slot. Then "slot saved last", "highest slot" and "characters - 1" agree. Otherwise `+0x49` is left alone and `ContinueReady` = false | observed (E6) / inferred meaning |

The template must be fresh (`TemplateProblems`):

- map m18_01;
- under 5 min played;
- 0 deaths, NG+ 0, no boss;
- version text `1.03.1`;
- the serial copies agree;
- the menu record matches the entry;
- the entry's section table chains as on all 5 of Michael's characters: A/B at 0x5C, D->E->C, A->F (0x16D01)->G->H,
  H = G + 0x50 -> I (0x20004) -> J (0x2C), +0x60 = 0.

Observed on Michael's file: HAVAL (slot 5) and Achilles (slot 2) qualify. Plato x2 and MIKEBTC do not: they were played,
are outside the Asylum, have deaths and bosses.

### DS2 (`Ds2SlotProvisioner`, provision-ds2.md 1-4)

| Step | Where | Label |
|---|---|---|
| Empty slot | the reader sees no character **and** both Data List records (`USER_DATA000` at 0x380 + 0x1F0(n-1), `USER_DATA022` at 0x34 + 0x1F0(n-1)) are all zero | observed on slots 5-10 |
| Entries | `USER_DATA00n` (character) and `USER_DATA0(10+n)` (world) = the template's, byte for byte | observed |
| Records | the whole 0x1F0-byte record into both copies; play time (`+0x154+0x78`, which exists only there) = 0 | observed / inferred safe |
| Not touched | `USER_DATA000` block 3 (SteamID, options), `USER_DATA021` (regulation), the header bytes, every other slot | observed |

The template must be fresh:

- both block chains walk to the length prefix;
- a name, and SL = sum - 53;
- a DS2 class byte;
- the 022 record holds the name;
- under 30 min played;
- deaths 0 in both copies;
- no bloodstain: u32 souls at `+0x1808` = 0 and map `+0x180C` = -1. Observed: MIKE has 30 souls in 0x0A020000, ACHILLES
  99,999,999 in 0x132A0000, "test" none;
- NG+ 0, no boss, at most 2 bonfires lit.

Observed: only slot 3 "test" qualifies.

- MIKE has deaths and a bloodstain.
- ACHILLES has 86 bonfires and 32 min.
- Slot 4 has no name and SL 1 != sum - 53: a pre-creation slot.

### DS3 (`Ds3SlotProvisioner`, provision-ds3.md E1-E6). For a restore only

- **Empty slot:** in-use byte `+0x1098+n` = 0 **and** slot data all zero. A slot deleted on the load screen keeps its data
  and is never overwritten.
- **Edits:**
  - the slot entry = the source's;
  - the SteamID64 at `u32[+0x58] + 0x6F` = the target's `USER_DATA010 +0x8`;
  - the 554-byte load-screen entry;
  - the in-use byte.
- **Left alone:**
  - `+0xFE8`: the writer's MakeLastPlayed sets it;
  - header `+0x24` (unknown): it travels with the copy;
  - the stale bytes after the entries.
- **Source checks:** layout parses, version 0x62, and the slot's SteamID field holds the source file's SteamID. A source
  that holds the Seamless Co-op goods 589000-589005 is flagged, because `Ds3SaveWriter` refuses to write them back
  (provision-ds3.md E9; still open).
- **Policy:** `NewSlotWriter` refuses DS3 unless `NewSlotOptions.AllowDs3Restore` is set, and answers with
  `ProvisionAsk.CreateCharacterInDs3`.

### Templates (`SlotTemplate`)

- **Format:** JSON (`"format": "dscollection-slot-template"`, version 1). It holds:
  - the parts as base64, each with its SHA-256;
  - the source file name, its SHA-256 and the slot;
  - the capture time;
  - what the slot read as (`SlotWorldState`);
  - for DS3, the source SteamID.
- **Load and save:** `Load` refuses a wrong format or version, a missing part and an edited part. `Save` never replaces a
  file unless asked, and never writes a `.sl2`.
- **Where it lives:** the suggested path is `%LOCALAPPDATA%\DSCollection\templates\<game>\slot-template.json`, beside
  `character.json`. It is the player's own save data and is never committed (README "Honesty rules"). Nothing is bundled.
- **Parts per game:**
  - DSR: entry + menu record (about 0.4 MB);
  - DS2: character + world entry + both records (about 0.6 MB);
  - DS3: slot + load-screen entry (about 0.8 MB). It holds Michael's SteamID, name and face.
- **`SlotTemplateStore`** (the launcher's one call): `Provision(game, input, output, captureFromSave)` loads the stored
  template. With none stored and `captureFromSave`, it captures the youngest usable fresh slot of the save itself, stores
  it and uses it. A damaged file asks `ReplaceTemplate`. `SlotTemplate.Id`, for example
  "dsr-fresh HAVAL 11 s, DRAKS0005.sl2 slot 5, <12 hex of the part hashes>", comes back as `ProvisionResult.TemplateId`.
- **Cross-file (observed):** HAVAL's template from Michael's file provisioned slot 2 of the DSRSave third-party sample.
  All checks passed. The serial became 0x3A and Continue was ready. That fits "DSR has no account binding"
  (provision-dsr.md E1.4).

### Into the master flow (`NewSlotWriter.Write`)

`Write(master, target, savePath, template, outputPath, options)`:

1. **Refuses** when there is no master (ask `CreateCharacterInDs3`), when the master is already linked to that game (write
   the linked slot instead; a second copy would split the character), and for DS3 without `AllowDs3Restore`.
2. **Provisions** into a temp file next to the output. With no template, the result asks to confirm the save's own fresh
   slot (`ConfirmTemplate`, naming it). With `CaptureTemplateFromSave` it captures that slot silently instead, and returns
   it in `CapturedTemplate` for the launcher to store.
3. **Plans** with `Migrator.Plan(master, target, slot, provisionedCharacter, options with TargetClass = the slot's class)`.
   `MakeLastPlayed` is dropped, with a warning, when the provisioner says Continue cannot point there (DSR gap case).
   The reverse also happens: in the DSR "next slot" case the provisioner itself points `+0x49` at the new slot, so
   Continue moves even with `MakeLastPlayed = false`. The result then carries the warning "MakeLastPlayed was not asked
   for, but provisioning DSR slot n moved USER_DATA010 +0x49 …" (verification fix).
4. **Writes** with the game's unchanged writer, from the temp file to the output.
5. **Checks** against the **original** input:
   - same length, every MD5 valid;
   - the changed entries within `AllowedEntries`: DSR `00(n-1)` + `010`; DS2 `000` + `00n` + `0(10+n)` + `022`; DS3
     `00n` + `010`;
   - every other byte identical, every other character reads the same, the input unchanged.

   Then it deletes the temp file. `Committed` is the master linked to the new slot.

## 2. Proof on copies of Michael's saves (observed)

Test file: `tests/DSCollection.Core.Tests/Provision/ProvisionTests.cs`. Inputs: copies in `scratch/provision/inputs/`.
Outputs and `slots.json` / `masters.json` are in `scratch/provision/`; most outputs are deleted after their checks to save
disk space. The SHA-256 of `data/saves` was checked before and after every test and never changed:

- DRAKS0005 `48b28c5c`;
- DS2SOFS0000 `8a8ad45d`;
- DS30000 `0eb0694d`;
- BonfireCollection `87828fcd`.

| Test | What it does | Result |
|---|---|---|
| `Every_empty_slot_of_every_save_takes_a_provisioned_slot` | Provisions every empty slot (DSR 6-10, DS2 5-10, DS30000 3-9, BonfireCollection 3-9 = 25) from the template. Then an **independent** BND4 walk (no Core code), `MigrationSaves.Read` of every slot, and a check that the new slot reads exactly as the template character | **25 of 25 pass**: only the allowed entries changed, the other characters are identical, and the new slot equals the template (DS2: play time 0). DSR `ContinueReady` only for slot 6 |
| `Master_goes_into_every_new_slot_and_comes_home_byte_identical` | Each of the 6 DS3 characters (both files) goes into every empty DSR and DS2 slot (66 runs). For completeness, DSR MIKEBTC and DS2 MIKE go into every empty slot of both DS3 files (28 runs). Each run: `NewSlotWriter.Write`, independent container check, re-read against the plan, other slots unchanged, `ReadBackDetailed` (must report no change), then a plan home (no vault, no lossy step) written into a copy of the source save | **94 of 94 pass. Every home file is byte-identical to the source save.** DSR: MakeLastPlayed only in slot 6 (asserted) |
| `Refusals_write_nothing_and_say_what_to_ask` | Occupied targets (DSR 5, DS2 4, DS3 0), no template, a wrong-game template, an edited template, output = input, a missing save. Played slots as templates. DS3 policy, an already-linked master, and silent capture | All refused with no output file. HAVAL and Achilles are the only DSR templates, "test" the only DS2 one. Silent capture picks HAVAL and writes slot 6 |
| `A_full_save_asks_to_free_a_slot` | Provisions DSR 6-10 and DS2 5-10 one after another, each output the next input. Then once more | 10 characters each, DSR serials 1..10 unique, stamps unique, `+0x49` = 9 (Continue follows each new slot). The 11th asks `FreeSlot` |
| `The_template_store_captures_once_and_reuses_it` | `SlotTemplateStore` in a temp folder: without capture it asks; with capture it stores HAVAL / "test" and provisions slot 6 / 5; the stored template gives the same bytes again; a truncated file asks `ReplaceTemplate` | pass |
| `A_template_survives_save_and_load_and_rejects_edits` | `Save`/`Load` round trip for all four templates; one base64 character edited | Equal after the round trip; the edited file is refused |
| 3 tests without saves | Ask sentences, template format and hash refusals, `NewSlotWriter` argument refusals | pass |

**Determinism (observed).** The silent-capture run and the explicit run of DS3 MWP into DSR slot 6 give the same file,
SHA-256 `01e3ba12…`.

**Example outputs for the in-game checks** (from this run, under `scratch/provision/`; regenerated by the tests):

| File | What | SHA-256 |
|---|---|---|
| `masters/DS30000-1-to-DRAKS0005-6.sl2` | DS3 MWP as a new DSR slot 6 (Continue = slot 6) | `01e3ba12…` |
| `masters/DS30000-1-to-DS2SOFS0000-5.sl2` | DS3 MWP as a new DS2 slot 5 (MakeLastPlayed) | `5b67446a…` |
| `masters/DRAKS0005-4-to-DS30000-3.sl2` | DS3 restore check: DSR MIKEBTC into a copy of DS3 MP, slot 3 | `9ab63ede…` |
| `slots/DRAKS0005-slot6.sl2`, `slots/DS2SOFS0000-slot5.sl2` | The bare provisioned slot (template only) | `3239cd45…`, `83ee48e0…` |

## 3. The world state a new slot starts with (observed)

Read back from the provisioned outputs. The `StartsWith` field of `slots.json` holds the same data for all 25 slots.

| | DSR (template HAVAL, slot 5) | DS2 (template "test", slot 3) | DS3 (copy of MP, slot 2; restore only) |
|---|---|---|---|
| Class, SL, stats | Warrior SL 4 [11 8 12 13 13 11 9 9] | Sorcerer SL 11 [5 6 5 12 3 7 8 14 4] | Knight SL 9 |
| Map, position | m18_01 Undead Asylum, in the cell. Position candidate (-13.66, 184.74, -45.82) | m10_02 Things Betwixt. Position (-180.4, 12.0, -139.6) | DS30000: m40, Firelink reached. BonfireCollection: m47 (mod map) |
| Play time | 11 s (copied) | **0** (reset) | 3:40 (DS30000), 6:37 (BonfireCollection) (copied) |
| Deaths, NG+ | 0, NG | 0, NG (playthrough 1), no bloodstain | 0 / 3, NG |
| Bosses | none | none | Iudex Gundyr |
| Bonfires | not read for DSR | 2650 (TB) and 40250 (Echoes of Lordran mod) | 3 lit (reader rows 0, 2, 3) |
| World flags | 179 set bits in world section F (0x16D01 bytes). provision-dsr.md counts 202 event flags by its own grid. Both are default world state, not progress | per-map data for TB and m19_42 only (provision-ds2.md 5.1) | 154 / 161 set bits in event-flag section 0x38 |
| Template items (displaced to the vault on the first write) | 8 (hilt, Warrior armor, Master Key, Darksign, Black Separation Crystal...); 7 displaced | 24; 14 displaced | 11; 8 displaced |
| Other | serial = max + 1, newest stamp; HAVAL's face and gender | Sorcerer look; the world assumes Michael's mod | The source's face, SteamID (same account), header +0x24 |

**Consequence for the stats (observed).** `Migrator.Plan` builds the stats on the template's class row. So the new copy
is never below that row: DS3 MP (SL 9) becomes DSR SL 4 on the Warrior row and DS2 SL 11 on the Sorcerer row. This is the
existing StatTranslator rule (launcher-save-sync.md 2.7), not a provisioning effect. provision-ds2.md 4 recommends a
Deprived DS2 template, so that the class row is as low as possible.

## 4. What else stays the same (observed)

- **Writers:** `DsrSaveWriter`, `Ds2SaveWriter` and `Ds3SaveWriter` are unchanged except for one message. Each still
  refuses an empty slot, now with "provision the slot first (…SlotProvisioner; for the master, Migration.NewSlotWriter)".
- **`WritePlan` members:** unchanged.
- **DSR last-played:** the writer's own check accepts a provisioned slot 6 as "already the newest; nothing to write"
  (observed). In slots 7-10 it would refuse, so `NewSlotWriter` drops MakeLastPlayed there.
- **DSR side effect of a slot 7-10 provision (observed in verification):** the new slot gets the newest save stamp but
  `+0x49` stays on the old slot. From then on that file no longer passes the writer's last-played rule, so **every** later
  `MakeLastPlayed` write on it is refused, for any slot, until the game itself saves. Example: on the original file a
  `MakeLastPlayed` write of HAVAL (slot 5) is accepted ("already the newest"); after a slot-7 provision the same write is
  refused ("+0x49 reads 4, but the slot saved last is slot 7"). This fails safe: a refusal, never a wrong byte. Giving the
  new slot an older stamp instead would make the file look as if it tells the three readings of `+0x49` apart, and the
  writer would then write `+0x49` on evidence the game never produced, so it was not changed.
- **Other characters:** their bytes never change (container walks), and they read the same (JSON of every `GameCharacter`).

## 5. What the launcher asks the player (`ProvisionAsk`)

The exact text is `SlotProvisioners.AskText(ask, game, savePath, candidate)`. Each provisioner fills it into
`ProvisionResult.AskUser`.

| Ask | When | What the player sees (DSR / DS2) |
|---|---|---|
| `ConfirmTemplate` | No template is stored, but the save has a fresh slot | "Use Dark Souls Remastered slot 5 'HAVAL' (Warrior, 0:00:11 played, 0 bosses) as the starting point for your Dark Souls Remastered copy? It stays as it is. Your character gets a new slot of its own that starts with that slot's world." DS2 adds "(2 bonfire(s) lit)" for "test" |
| `CreateFreshCharacter` | No template and no fresh slot | DSR: "Start Dark Souls Remastered offline, choose New Game, create any character (any class and name), and quit to the title as soon as you can move in the Undead Asylum cell. …". DS2: walk to the crones' hut in Things Betwixt, finish creation (Deprived fits best), rest at the first bonfire, quit |
| `FreeSlot` | All 10 slots are used, or hold deleted characters | "All 10 character slots of DRAKS0005.sl2 are in use. Delete one character you no longer need in …'s load menu, then start again." DS3 (restore only): "… in use or still hold a deleted character, which the launcher never overwrites. Restore into another Dark Souls III save file." A DS3 deletion keeps the slot's data, so deleting would not help (verification fix) |
| `StartGameOnce` | The save file is missing or does not read | "… was not found or does not read. Start … once (offline) until its title screen shows, quit, then start again." Whether DSR/DS2 write the file before a character exists is **unknown** (provision-dsr.md (c), provision-ds2.md 6) |
| `ReplaceTemplate` | The stored template is for another game, edited, or of another game version or entry size | "The stored … starting point no longer fits …. Confirm a fresh … character again …" |
| `CreateCharacterInDs3` | No master, or a DS3 target outside a restore | "Create your character in Dark Souls III first (New Game in DS3). The launcher then keeps the DSR and DS2 copies of it for you." |
| `None` | A refusal with nothing for the player to do (an occupied target slot, output = input, an internal check) | the problem text only |

Michael today (observed): DSR answers `ConfirmTemplate` (HAVAL) and DS2 answers `ConfirmTemplate` ("test"). After one
confirmation each, or with `CaptureTemplateFromSave`, nothing is asked again.

## 6. Required call-site edits in other threads' code (described, not made)

**Round 4 (integration):** the one-character connection described below is made. `CoreSlotProvisioner` in
`src/DSCollection.Launcher.Model/OneCharacter/` wraps `SlotTemplateStore` (templates in `<launcher folder>\templates\`), and
`SlotProvisioners.For(store)` is the default everywhere. The launcher's DSR slot 6 and DS2 slot 5 files are byte-identical
to `masters/DS30000-1-to-DRAKS0005-6.sl2` and `masters/DS30000-1-to-DS2SOFS0000-5.sl2` (observed). Items 1-3 below are
done through the one-character thread's `SaveWriteStep` and guards. Items 4 and 5 (Godot, adoption after DS3) stay open. See
[`../round4-results.md`](../round4-results.md).

These files are not this thread's. The behaviour above is in Core and ready to call.

**Connecting the one-character thread (observed in the working tree on 2026-10-30, uncommitted, another thread's files).**
`src/DSCollection.Launcher.Model/OneCharacter/` declares its own launcher-side `ISlotProvisioner`:

- `Supports(Game)` and `Provision(ProvisionRequest(Game, InputPath, OutputPath, MasterName, ClassName))`;
- it returns `ProvisionResult(Ok, Slot, ChangedEntries, TemplateId, Checks, Warnings, Problems)`;
- `ProvisionChecks.AllowedEntries` is the same set as `NewSlotWriter.AllowedEntries`;
- the default is `SlotProvisioners.Default = NoSlotProvisioner.Instance`, which refuses.

Those type names are the same as Core's, in another namespace. So an adapter file needs an alias. The whole adapter, for
that thread to add (not written here):

```csharp
using CoreGames = DSCollection.Core.Games;
public sealed class CoreSlotProvisioner(CoreGames.SlotTemplateStore? store = null, bool captureFromSave = false) : ISlotProvisioner
{
    readonly CoreGames.SlotTemplateStore _store = store ?? new();
    public bool Supports(Game game) => game is Game.Dsr or Game.Ds2;   // DS3 is created by the player
    public ProvisionResult Provision(ProvisionRequest q)
    {
        var r = _store.Provision(q.Game, q.InputPath, q.OutputPath, captureFromSave);
        IReadOnlyList<string> problems = r.AskUser is { } ask ? [.. r.Problems, ask] : r.Problems;
        return new ProvisionResult(r.Ok, r.Slot ?? -1, r.ChangedEntries, r.TemplateId, r.Checks, r.Warnings, problems);
    }
}
// at start-up: SlotProvisioners.Default = new CoreSlotProvisioner(captureFromSave: <Michael confirmed once>);
```

Some points for that thread:

- Its `SaveWriteStep` then plans and writes as today.
- The DSR gap case: Core's `ContinueReady` is false there. Its writer call should then retry without MakeLastPlayed,
  which `SaveWriteStep` already does when the writer refuses it.
- `captureFromSave: false` keeps the one-time confirmation. With it, `AskUser` names the slot to confirm.

The list below is the same in prose, for a launcher without that thread:

1. **`Launcher.Model/Launch/SaveWriteStep.cs`** (launcher-save-sync.md 2.2, provision-ds3.md E8):
   - **No master** (lines 155-163 today): for DSR or DS2, **refuse** instead of importing the selected slot. Return
     `StepResult.Abort(SlotProvisioners.AskText(ProvisionAsk.CreateCharacterInDs3, game))`. Import only in DS3.
   - **Master not linked to this game** (lines 114-118 today; it aborts "pick the save and a character slot to write over"):
     1. Find the save with `SaveLocations`.
     2. Load the template from `SlotTemplate.DefaultPath(game)`, or null.
     3. Call `new NewSlotWriter(migrator).Write(master, game, savePath, template, tempNextToSave)`.
     4. Then use the same backup, verify and atomic-replace path as today.
     5. On `Ok`: store `CapturedTemplate` if set, store `Committed`, and record `provisioned = true`, the slot and the
        template's `SourceSha256` in `sync-<game>.json`.
     6. On `Ask != None`: abort with `AskUser`, and let the UI show it.
   - **`SaveVerifier.AllowedEntries`** (line 709): for a provisioning write it must also allow DS2's world entry
     `USER_DATA0(10+n)`. Use `NewSlotWriter.AllowedEntries(game, slot)`, which lists it.
2. **`ReadBackStep`**, or a new `AdoptStep` after DS3 exits (provision-ds3.md E8.3): with no master, adopt the DS3 slot
   that is new since the launch. That is the occupied slot that was not there before; if several are new, the newest play
   time wins, or ask. Use `Migrator.Import` with the slot's class. Nothing is written.
3. **Online guard** (all three games): refuse a launch on FromSoftware's servers when `sync-<game>.json` records a launcher
   write or a provisioned slot, unless `AutoBootSettings.OfflineConfirmed` is set (read only here) or the Seamless Co-op /
   private-server path is used. Every provisioned slot is launcher-written (`SlotProvisioners.OnlineRule` is in every
   provision's warnings).
4. **Godot `src/DSCollection.Launcher`** (cannot be built here):
   - hide the DSR and DS2 slot pickers once provisioning is on;
   - show `AskUser` as a one-time dialog with Yes/No for `ConfirmTemplate`, and as plain text otherwise;
   - on first run, show only "Create your character in DS3";
   - show "Offline / Seamless only" on all three games once the master has been written.
5. **`dsc`** (`src/dsc`, not this thread's): an optional `dsc provision <save> --template-from <save> --slot N --out <out>`
   would expose the same code for manual tests.

## 7. Risks and open items

| # | Risk | Label |
|---|---|---|
| 1 | **A game may not load or list a cloned slot.** DS2 is the most doubtful: er-save-manager warns that a never-created slot stays blank on the load screen. That tool syncs only some record fields; this code copies the whole record | unknown (in-game check 1) |
| 2 | DSR serial `+0x16C`/`+0x188`: max + 1 copies the game's pattern; what the game does with it is unknown | inferred |
| 3 | DSR Continue (`+0x49`) is set only for the next slot after the last character with no gap. Michael's file: slot 6 | observed / inferred |
| 4 | The template's class, face and world come along. DS2 "test" is a Sorcerer whose world holds Echoes of Lordran state (bonfire 40250); in vanilla DS2 that is unknown | observed / unknown |
| 5 | A fresh install has no template. The ask is `CreateFreshCharacter`. Bundling one needs Michael's OK (README rule; provision-dsr.md (c)) | inferred |
| 6 | DS3 Seamless goods 589000-589005 block DS3 writes (provision-ds3.md E9). Not fixed here: it is a writer/catalog change, flagged on capture and provision | observed in research |
| 7 | Steam Cloud or OneDrive could restore an older save over a provisioned one (launcher-save-sync.md 8.4) | unknown |
| 8 | Seamless Co-op plays its own save file: provision the file the launch mode really uses | source (provision-ds2.md 7) |

## 8. Needs in-game check (ordered, offline, on backups)

1. **DSR:** copy `scratch/provision/masters/DS30000-1-to-DRAKS0005-6.sl2` over a backup of `DRAKS0005.sl2`.
   - The load menu lists 6 characters.
   - Continue loads slot 6, MWP SL 14, in the Asylum cell with the written gear.
   - Rest, quit, reload. Slots 1-5 still load.
   - Did the game rewrite the record preview, the stamp and the serial?
2. **DS2:** copy `masters/DS30000-1-to-DS2SOFS0000-5.sl2`, with Echoes of Lordran loaded.
   - Slot 5 shows on the load screen with its name and level, and loads in Things Betwixt.
   - Continue loads it.
   - Play time and deaths show 0.
   - Slots 1-4 are unchanged.
3. **DS3 restore (optional):** `masters/DRAKS0005-4-to-DS30000-3.sl2` lists 4 characters, and the 4th (reader slot 3,
   MIKEBTC) loads.
   - Header +0x24 is shared with slot 2 MP; whether that matters is unknown.
4. After each check, run `dsc show` on the file the game saved, to see what the game rewrote.

## 9. Test status

- **Provision tests:** all 9 pass (observed), plus the 5 regression tests of the verification (`ProvisionVerifyTests`,
  14 in all).
- **Whole suite:** 268 tests: Core 211 (202 before + 9 new), Launcher.Model 57. That count is from this thread's copy of
  the tree; the one-character thread's uncommitted files are not in it.
- **Two Core tests fail without these changes too.** Observed with this thread's files stashed:
  - `ItemCatalogTests.CatalogFilesAreUpToDate` ("data/items/unmapped.tsv is out of date");
  - `ItemStandardTests.NativeItemsWaitInTheStashAndProgressionRingsStayGameBound` (NullReferenceException).

  Commit `e13f83e` ("Item standard update…") changed `data/items/standard/item-standard.tsv`. The generated
  `coverage.tsv` / `unmapped.tsv` now differ (the goods counts dropped; inferred cause). That is the item thread's to
  regenerate.
- **Disk space:** with about 2 GB free on the shared disk, the writer tests (`Writers.*`) fail with "No space left on
  device" when the whole suite runs at once. Run class by class, all 30 pass (observed: Dsr 9, Ds2 10, Ds3 11).
- **Everything else passes.**

## 10. Verification (adversarial check, 2026-10-30)

Re-run on copies of the real saves in a separate tree (`/tmp/work-provverify`). Labels as above.

**Reproduced (observed):** the 9 provision tests pass; the example outputs in `scratch/provision/` have the SHA-256 listed
in section 2, and the four real saves still have theirs; the master examples list the new name and SL in the load-screen
records too (DSR menu record slot 6 "MWP" SL 14, `+0x49` = 5; DS2 slot 5 "MWP" SL 21 in both records, last-slot field 4,
play time 0). With the disk full, the writer and new-slot runs failed cleanly with "No space left on device" and left no
temp or partial file behind.

**Defects found and fixed (each has a test in `ProvisionVerifyTests` that fails on the code before the fix, except the
fourth, which guards behaviour that already held):**

1. `NewSlotWriter.Write` with `CaptureTemplateFromSave` and `SlotTemplateStore.Provision` with `captureFromSave` **threw**
   `InvalidDataException` on a save that does not read, instead of answering `StartGameOnce`. The adapter in section 6
   calls the store without a `try`, so the launcher would have seen an exception. Both now return `StartGameOnce`, and a
   refused capture returns `CreateFreshCharacter`.
2. `NewSlotWriter` with `AllowDs3Restore` + `CaptureTemplateFromSave` and no source captured the first character of the
   **target** DS3 file and cloned it into a new slot (read from the code; the regression test fails on the old code).
   That is a silent self-copy, not a restore. Capture is now DSR/DS2
   only, as in `SlotTemplateStore`; DS3 asks `CreateCharacterInDs3`.
3. The DS3 `FreeSlot` sentence told the player to delete a character, which never frees a DS3 slot (see section 1).
4. `NewSlotWriter`: an exception other than IO/InvalidData **after** the writer had put the output in place would have
   left an unverified file at the output path. Now any failure after the write (except out-of-memory) moves it to
   `.rejected`. The corruptions tried here (entry count, truncation, entry offset, a flipped byte) were all already
   caught; the test keeps it so.
5. The DSR Continue move without `MakeLastPlayed` (section 1, "Into the master flow") is now reported as a warning.

**Open, not changed (reasons above):** the DS2 deleted-character case (section 1; unknown how the game deletes, source
only); the DSR slot 7-10 stamp side effect (section 4); a DS2 or DS3 `MakeLastPlayed` that the writer refuses (a last-slot
field that does not validate) fails the whole new-slot write rather than retrying without it, which is safe but differs
from the DSR handling (inferred from the writers' code, no such file seen); `SlotTemplateStore.Provision` stores a
captured template before it knows whether the provision succeeds (harmless: the player confirmed it).

## Sources

- **This repo:**
  - `docs/research/provision-dsr.md`, `provision-ds2.md`, `provision-ds3.md` (layouts, evidence, other tools);
  - `write-dsr.md`, `write-ds2.md`, `write-ds3.md` (writer rules);
  - `launcher-save-sync.md` (SaveWriteStep);
  - `README.md` (honesty rules).
- **Code read (not changed):** `src/DSCollection.Launcher.Model/Launch/SaveWriteStep.cs` (lines 114-118, 155-163,
  `SaveVerifier` at 707), `ReadBackStep.cs` (line 67), `src/DSCollection.Core/Launch/AutoBootSettings.cs`
  (`OfflineConfirmed`).
- **Third-party save:** the DSRSave sample `DRAKS0005.sl2` (Piroshkiv/DSRSave @ 69f926a, Apache-2.0), read from
  `/tmp/work-dsrv/extra/DSRSave-sample.sl2`. Used only for the cross-file run and the stale-serial observation.
