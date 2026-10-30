# One character: created in DS3, kept in DSR and DS2 by the launcher

Date: 2026-10-30. Code: this working tree (not committed). Thread: onechar, plus a verify pass (section "Verify pass").

**Michael's decision (2026-10-30):** there is only **one** character. He creates it in DS3, the home game. The launcher keeps
the DSR and DS2 copies of it in sync behind the scenes. He never manages three saves and never creates a character in DSR
or DS2 himself. A character the launcher wrote (modded) is never played on FromSoftware's servers: offline, or Seamless
Co-op / the private server only.

This page describes what was built for that on top of Core and the launch steps (`SaveWriteStep`, `ReadBackStep`,
[`launcher-save-sync.md`](launcher-save-sync.md)), what Michael clicks, and the exact call-site lines for the Godot
launcher, which cannot be built here.

Labels follow the REA method used in the other research pages:

- **observed**: seen here, in tests or `dsc` runs on copies of Michael's saves.
- **inferred**: follows from code or docs, not seen.
- **unknown**: not settled.

Nobody has run a game here. Everything about how a game reacts is inferred or unknown, and listed under "Needs in-game
check".

## Short answer

1. **Create** (observed). Michael picks a DS3 character. `OneCharacterService.Create(ds3Save, slot)` imports that slot as
   the master character (`Migrator.Import`; origin DS3). It writes `character.json`, `one-character.json` (the origin) and
   `sync-ds3.json`. **The save is only read.** There is only one master: a second create is refused unless `replace` is set.
   With `replace`, the old master's files are archived under `backups\replaced\<stamp>\` first.
2. **DSR and DS2** (observed with a test provisioner). Before a launch, `SaveWriteStep` in the one-character mode asks the
   slot provisioner (`ISlotProvisioner`, defined here) for a new slot when the master has none in that game. It checks the
   provisioned file independently, writes the master into the new slot with the existing writer, and marks it last played.
   It replaces the save **once**, with both steps or neither. The slot selected in the UI is ignored.
3. **DS3** (observed). The origin slot is linked from the start, so a DS3 launch writes into it like any other game.
4. **Read-back** (observed). After any game exits, `ReadBackStep` folds souls, levels and items into the one master. The
   whole cycle DS3 -> DSR (new slot) -> DS2 (new slot) -> DS3 keeps every soul and every level (test
   `Whole_cycle_souls_and_levels_earned_in_every_game_flow_into_the_one_master`).
5. **Online rule** (observed in tests). `OnlineGuardStep` runs before the save write. It refuses a retail (Steam) start of a
   launcher-written character unless offline is confirmed. Seamless Co-op and the private server pass. At the call site its
   route and its offline answer come from the guard thread's `OfflineGuardStep` (which judges the starter that will really
   run), never from a self-declared checkbox (section 9; verify pass).
6. **`dsc character create | status | sync | readback`** runs the same code from the command line (observed, transcript
   below).
7. **Round 4: Core's provisioners are connected** (observed; [`../round4-results.md`](../round4-results.md)).
   `CoreSlotProvisioner` (Launcher.Model) wraps Core's `DsrSlotProvisioner` and `Ds2SlotProvisioner`, and
   `SlotProvisioners.For(store)` hands it to every caller that passes no provisioner (the launcher, `dsc character`). The
   first DSR and DS2 copy asks one question each ("Use DSR slot 5 'HAVAL' ... as the starting point?",
   `SaveWriteReport.ProvisionQuestion`); a yes is `OneCharacterService.ConfirmTemplate` (`dsc character template --accept`).
   `LauncherWiring` puts the guard, the one-character steps, the starter override and the boot settings in one call; it
   replaces the section 9 snippet (round4-results.md, "Call site"). The text below this item describes the state before
   round 4. **Before round 4:** no real provisioner existed. `SlotProvisioners.Default` is `NoSlotProvisioner`,
   so a DSR or DS2 launch of a master with no copy there is refused with a clear message, and nothing is written. The
   integration sets that property to an adapter over Core's provisioners (section 7). It is an adapter, not a one-liner:
   Core's `ISlotProvisioner`, `ProvisionResult` and `SlotProvisioners` have the same names as these and a different shape.
   Observed in the verify pass: through such an adapter, Core's DSR and DS2 provisioners pass every launcher check on
   copies of Michael's saves (DSR slot 6 from HAVAL, DS2 slot 5 from "test"), and DSR last-played is then
   `SetUnconfirmed`, not refused.

## Verify pass (2026-10-30)

An adversarial pass over this thread's work, on copies of Michael's saves in `/tmp/work-onecharv`. Each defect below was
first reproduced by a failing test (observed), then fixed; the tests are in
`tests/DSCollection.Launcher.Model.Tests/OneCharacter/OneCharacterVerifyTests.cs` (9 tests).

| # | Defect (observed before the fix) | Fix |
|---|---|---|
| V1 | A provisioner that also changed **another slot's DSR load-menu record** (one face byte of slot 1's 400-byte record in `USER_DATA010`) passed every check, and the launcher **wrote that save over Michael's**. `USER_DATA010` is an allowed entry, and the reader does not read that byte, so neither the container check nor "every other slot reads as before" saw it. This is the DSRSave tool's copy-window bug (provision-dsr.md E2.6) | `ProvisionChecks.SharedEntries`: inside the shared menu entries only the new slot's bytes may differ (`ProvisionChecks.SlotRanges`, decrypted, from Core's layout constants). DSR `USER_DATA010`: the slot's record, its occupancy byte, `+0x49`. DS2 `USER_DATA000` / `022`: the slot's Data List record. DS3 `USER_DATA010`: the slot's load-screen entry and in-use byte |
| V2 | The same for **DS2**: a change to MIKE's Data List record in `USER_DATA000` was accepted and written | as V1 |
| V3 | A provisioner that **wrote its input** was refused, but the message said "The DSR save was not changed", which was false, and the bytes as they were were not kept | the save's bytes as read are kept in `backups\<game>\`, and the message names that file and says the save was changed. The save is not put back automatically: the step cannot tell the provisioner from another program |
| V4 | `Create(..., replace: true)` whose `character.json` could not be saved (a folder in the way of `character.json.tmp`) had already **removed the old master's `one-character.json` and sync records**. The old master stayed, without its records (its pending read-backs and launcher-copy marks were lost), and the message did not say so | `CharacterStore.RestoreArchived` puts them back from the archive. `ArchiveForReplace` puts back what it already removed when a delete fails part way, and throws `ArchiveIncompleteException` (with `Undone`) when it cannot; "nothing was changed" is only said when it is true |
| V5 | `FindSaveOnDisk` fell back to **another Steam account's save** when the DS3 origin's account had none, so a launch could create a copy of the master in another account's (another player's) save | when the origin's account is known, only that account's save is taken; none means the abort "start DSR once to its title screen". `OneCharacterService.SaveRoots` lets tests scan fake folders |
| V6 | Section 9 told the call site `offlineConfirmed: g => _ui.PlayOffline \|\| SteamOfflineMode.IsOffline(...)`: a checkbox ticked once lets a modded character start retail **online** whenever Steam is online, and the route came from the Multiplayer tab's mode, not from the starter that will run. It also contradicted the guard thread's call site (offline-guard.md section 5) | section 9 now uses offline-guard.md section 5: `OfflineGuardStep` first, its `StarterOverride`, and `OnlineGuardStep` fed from it. No `PlayOffline` setting |

Checked and **not** a defect (observed unless marked):

- Without `OneCharacter` the step behaves as at HEAD: the 57 earlier Launcher.Model tests pass, and the diff only adds
  branches guarded by `one != null`, `provision` or `DryRun` (inferred from the diff).
- A provisioner that throws, or that leaves a half file: the launch is refused, the save, `character.json` and the game
  folder are as they were.
- A DS3 launch naming another DS3 file than the origin (`BonfireCollection.sl2`) is refused ("linked to") and writes
  nothing.
- After a replace, the old master's DSR copy (slot 6) stays as it was and the new master gets slot 7; the slot selected in
  the UI (the old copy) is ignored; the online guard still holds.
- `dsc character` transcript re-run on fresh copies: the same exit codes and messages; Michael's four saves `48b28c5c` /
  `8a8ad45d` / `0eb0694d` / `87828fcd` before and after.
- The 7 unexplained failures of the first run: the verify pass hit a full disk (`/` 100%) once, and that run failed
  `SaveSyncTests` and many Core writer tests in the same way; they all passed again with space free. That supports the
  disk explanation (observed that a full disk causes such failures; that it caused that run's failures is inferred).
- `dsc character sync --write` on a symlink or hard link to `data/saves/...`: the atomic replace (`File.Move` over the
  path) replaces the link, not the reference file (inferred from rename semantics; not run).
- Launcher.Model: 113 of 113 pass in the verify copy (the 74 of this thread, 30 of the offline-guard thread, the 9 new).
  Core's `Cli` tests (5) pass with the `dsc` changes. The full Core suite was not re-run: its outputs under `scratch/`
  (about 700 MB) filled the shared disk.

## 1. What Michael clicks

### First run (no character yet)

| Step | Michael | Launcher (what runs) |
|---|---|---|
| 1 | Opens the launcher. The home page says "No character yet. Create one in Dark Souls III, then choose it here." The DSR and DS2 travel buttons are disabled. | `OneCharacterService.Status()` returns `NoCharacter` |
| 2 | Clicks **Travel to DS3** | `OnlineGuardStep`: no master and no launcher write yet, so a normal start is fine. `SaveWriteStep`: "no character yet: DS3 starts with its own save". DS3 starts unchanged |
| 3 | Creates his character in DS3 (New Game, class, name), plays, quits | nothing (the read-back has no master) |
| 4 | Back in the launcher: a "Choose your character" list shows the DS3 characters: name, SL, class, play time. The newest play time is preselected | `Candidates(ds3Save)` (Core `CharacterIndex`, read only) |
| 5 | Picks his character and clicks **This is my character** | `Create(ds3Save, slot)`. The DS3 save is only read |

From here on the home page shows one character, with one line per game, for example:

```
MWP, created in DS3; 0 souls; revision 1
  DSR: no copy yet; the first DSR launch makes one
  DS2: no copy yet; the first DS2 launch makes one
  DS3: slot 2 (created here) of DS30000.sl2, up to date, SL 17
```

### Every launch after that

| Michael | Launcher |
|---|---|
| Clicks **Travel to DSR** (or DS2, DS3). No slot picker | `PendingLoadoutStep`, then `OnlineGuardStep`, then `SaveWriteStep`, then the starter |
| | Online guard: a retail start needs "offline confirmed" (Steam offline mode, or his setting). Otherwise the launch is refused before anything is written |
| | First time in DSR/DS2: a new slot is created (the first empty slot after his other characters), the master is written into it, and it is marked last played. Later launches write the same slot |
| Plays and quits | `PostExit.RunAfterExitAsync` with `ReadBackStep`: what he earned flows into the master |

He never sees a DSR or DS2 slot number unless he opens the details. The slot the launcher made for him is shown
read-only, as "slot 6 (launcher copy)".

### Replacing the character

The only way to have another character is to replace this one. **Settings -> Character -> Start over with another DS3
character** shows the same list. A confirmation then says: "'MWP' is replaced by 'MP'. MWP is kept as a backup. Its
copies in DSR and DS2 stay in those saves and are no longer synced." `Create(ds3Save, slot, replace: true)` runs.

## 2. Files

| File | What |
|---|---|
| `src/DSCollection.Launcher.Model/OneCharacter/ISlotProvisioner.cs` | `ISlotProvisioner`, `ProvisionRequest`, `ProvisionResult`, `NoSlotProvisioner`, `ProvisionChecks` (the launcher's own checks of a provisioned file, including `SlotRanges` / `SharedEntries` since the verify pass) |
| `src/DSCollection.Launcher.Model/OneCharacter/SlotProvisioners.cs` | `SlotProvisioners.Default`: the one place the integration connects Core's provisioners |
| `src/DSCollection.Launcher.Model/OneCharacter/MasterOrigin.cs` | `OneCharacterOptions` (the switches for `SaveWriteStep`), `MasterOrigin` (`one-character.json`) |
| `src/DSCollection.Launcher.Model/OneCharacter/OneCharacterService.cs` | `Create`, `Candidates`, `Status`, `WriteStep`, `ReadStep`, `AddLaunchSteps`, `SyncAsync`, `ReadBackAsync`, `FindSaveOnDisk`, `SaveRoots` |
| `src/DSCollection.Launcher.Model/OneCharacter/OnlineGuardStep.cs` | `OnlineGuardStep : IPreLaunchStep`, `LaunchRoute`, `SteamOfflineMode` |
| `src/DSCollection.Launcher.Model/Launch/SaveWriteStep.cs` | New: `OneCharacter` and `DryRun` properties, the provision path; `SaveSyncRecord.Provisioned`, `ProvisionedUtc`, `TemplateId`; `SaveWriteReport.Provisioned`, `DryRun`, `ProvisionedPath`, `ProvisionChecks`; `SaveVerifier.OtherSlotsUnchanged` is now internal (shared with `ProvisionChecks`). The old behaviour is unchanged when `OneCharacter` is null |
| `src/DSCollection.Launcher.Model/Launch/CharacterStore.cs` | New: `OriginPath`, `LoadOrigin`, `SaveOrigin`, `ArchiveForReplace`, `RestoreArchived`, `ReplacedDirectory`, `ArchiveIncompleteException` |
| `src/DSCollection.Launcher.Model/Launch/ReadBackStep.cs` | unchanged (it already reads back every linked game) |
| `src/dsc/CharacterCommands.cs`, `Program.cs`, `dsc.csproj` | `dsc character ...`. `dsc` now references Launcher.Model, so it runs the launcher's own code |
| `tests/DSCollection.Launcher.Model.Tests/OneCharacter/` | `CloneProvisioner` (test provisioner), `OneCharacterTests` (12), `OnlineGuardTests` (5), `OneCharacterVerifyTests` (9, verify pass) |

On disk, in the launcher folder (`%LocalAppData%\DSCollection\`), in addition to [`launcher-save-sync.md`](launcher-save-sync.md) section 1:

| Path | Written by | What |
|---|---|---|
| `one-character.json` | `Create` | `MasterOrigin`: format `dscollection-one-character` v1, home game, name, save path, reader slot, class, created UTC, the archive it replaced |
| `sync-ds3.json` | `Create` (then the steps) | Written at create, so the DS3 save is known. Both hashes are the save's own (nothing written), `readBackPending` false, `slotSouls` the slot's souls |
| `sync-<dsr\|ds2>.json` | `SaveWriteStep` | As before, plus `provisioned: true`, `provisionedUtc`, `templateId` for a slot the launcher created |
| `backups\replaced\<utc stamp>\` | `Create` with replace | Copies of `character.json`, `one-character.json` and every `sync-*.json`, each checked byte for byte. Only then are the origin and sync records removed |
| `rejected\<game>\<stamp>_<save>.dsc-provisioning` | `SaveWriteStep` | A provisioned file that failed a check, kept for inspection |

Next to the save, only while a write runs: `<save>.dsc-provisioning` (the provisioner's output), then
`<save>.dsc-writing`. Both are removed on every path (observed: every one-character test checks that the game folder holds
only the save afterwards).

## 3. Create

`OneCharacterService.Create(homeSavePath, slot, replace)`:

1. Refused when the file is missing, or any of the three games is running ("quit it first, so the character is read as the
   game last saved it").
2. `SaveFiles.Detect`: the save must be a **DS3** save. A DSR save is refused with "the character is created in DS3"
   (observed: `The_character_is_created_in_ds3_only`, `dsc` run 3). A mod save such as `BonfireCollection.sl2` is a DS3
   save and is accepted (inferred from `Detect`).
3. The slot must hold a character, with a readable starting class. `Migrator.Import` must accept it, so the stats must
   add up. An empty slot is refused and the occupied ones are listed.
4. Under `CharacterStore.Gate`, the same lock the two steps hold:
   - **a master exists and `replace` is false**: refused, `character.json` unchanged (observed: "there is already 'MWP'.
     There is only one character: creating 'MP' replaces it.");
   - an unreadable `character.json` also counts as "a master exists";
   - with no `character.json`, stale `sync-*.json` or `one-character.json` from an earlier character also need `replace`;
   - with `replace`, `ArchiveForReplace` runs before anything is replaced. A failure to archive refuses the create; what
     it already removed is put back, and the message says so only when that worked (`ArchiveIncompleteException.Undone`).
5. `CharacterStore.Save(master)` backs up the previous `character.json` to `backups\character\`, as on every save. Then
   `one-character.json` and `sync-ds3.json` are written. If those two fail, the result is still OK, with a warning. If
   `character.json` cannot be saved after a replace archived the old master, `RestoreArchived` puts the old origin and sync
   records back, so the old master is left whole (observed: `A_replace_whose_character_json_cannot_be_saved_puts_the_old_records_back`).

What replacing does **not** do: the old master's slots in DSR, DS2 and DS3 stay in those saves as they are. They are
orphans now. The new master gets new DSR and DS2 slots on its first launch, after the old copies (inferred from the
provisioner contract: "first empty slot"). DSR has 10 slots and Michael uses 5, so a few replaces fill it. Cleaning up old
copies is not built (open item).

## 4. Before launch: `SaveWriteStep` with `OneCharacter` set

Only what differs from [`launcher-save-sync.md`](launcher-save-sync.md) section 2. Everything else is the same step and
the same code: the read-back first, the catch-up of missed read-backs, the loadout, the plan, the backup, the temp file,
`SaveVerifier`, the atomic replace, and the commit. Observed by the 57 earlier Launcher.Model tests, which still pass with
the old default.

| Case | One-character mode | Earlier mode (`OneCharacter` null) |
|---|---|---|
| No master, DS3 | Done: "no character yet: DS3 starts with its own save. Create your character in DS3, then choose it in the launcher". The save is untouched | the selected slot is imported as the master |
| No master, DSR or DS2 | **Abort**: "there is no character yet: create it in DS3 first ..." Nothing is imported (observed) | the selected slot is imported |
| Master, no link in this game | **Provision** (below). `request.Slot` is ignored, with a note | written over `request.Slot` (a throwaway character) |
| Master, linked, another slot selected | the linked slot is used, with a note | abort "select slot N" |
| No save path in the request or the record | `OneCharacterOptions.FindSave` (the service: `FindSaveOnDisk`, the same Steam account as the DS3 origin when its folder exists), else abort "start DSR once to its title screen ..." | no-op or abort |
| Linked launcher copy whose slot is empty now (deleted in game) | the link is dropped and a new slot is provisioned, with a note (observed: `A_launcher_copy_deleted_in_game_is_made_again`). Only for `provisioned` copies, never for the DS3 origin | abort "holds no character" |

**The provision path**, in order. Every failure aborts, and the save is not changed (each case observed in a test):

1. The provisioner must support the game. `NoSlotProvisioner`: "cannot create a DSR character (no slot provisioner for DSR
   is connected)".
2. `Provision(save -> <save>.dsc-provisioning)`. A refusal aborts and gives the provisioner's problems.
3. The save's SHA-256 must be unchanged: a provisioner must never write its input. If it changed, the launch is
   refused, the bytes as read are kept in `backups\<game>\`, and the message names that file (it does **not** say the
   save was left as it was). The save is not put back automatically.
4. `ProvisionChecks.Verify(save, provisioned, result, before)`:
   - the slot number is valid, and the slot held **no** character before;
   - the container: same length, every MD5 valid, the differing entries are exactly the provisioner's `ChangedEntries`
     and only allowed ones. DSR: `USER_DATA00(n-1)` and `010`. DS2: `00N`, `0(10+N)`, `000` and `022` (the world entry is
     allowed here, unlike in a plain write). DS3: `00N` and `010`. These are the sets in provision-dsr.md E1-E2,
     provision-ds2.md 3.1 and provision-ds3.md E1-E3;
   - inside the shared menu entries, only the new slot's part differs (`SharedEntries`, decrypted, byte for byte). DSR
     `010`: the slot's 400-byte record, its occupancy byte and `+0x49`. DS2 `000` and `022`: the slot's 0x1F0-byte Data
     List record. DS3 `010`: the slot's load-screen entry and in-use byte. Added in the verify pass (V1, V2): the reader
     does not read most of another slot's record, so the slot-level check alone let such a change through;
   - the file re-reads, the slot **holds a character now**, and every other slot reads exactly as before.

   A failure moves the file to `rejected\<game>\` (observed: a provisioner that also changed `USER_DATA001` was refused
   with "entries that differ [...] are not the writer's ChangedEntries"; one that left the slot empty was refused with
   "the slot holds a character now").
5. The new slot becomes the target. The plan runs on the provisioned file: target class from that file, then the writer
   from that file into `<save>.dsc-writing`, then `SaveVerifier.Verify(provisioned, written)`. The template's own shared
   gear goes to the game's `Displaced` vault (Core rule, as for any throwaway slot).
6. The backup (the save's bytes as read), the SHA-256 check, and the atomic replace. The save goes **from "no copy" to
   "copy written" in one move**: there is never a save on disk with an empty template character the master does not
   describe.
7. `sync-<game>.json` gets `provisioned: true`, `provisionedUtc` and `templateId`. These carry over to later writes of
   the same slot.

`MakeLastPlayed` stays on (the step's default). Observed with the test provisioner:

- DS2 slot 5: `SetUnconfirmed`;
- DSR slot 6: **Refused** by the DSR writer and written without it. The test clone leaves out the save-stamp and `+0x49`
  edits that provision-dsr.md (a) lists; with them the research saw last-played validate on slot 6 (inferred to carry
  over to the real provisioner).

`DryRun` (new, also for the earlier mode) stops after every check passes. It makes no backup, does no replace, and leaves
`character.json` and the records alone (observed: `Dry_run_provisions_writes_and_checks_temp_files_only`).

## 5. After exit: read-back

Unchanged `ReadBackStep`. It works for every linked game: the DS3 origin, and the DSR and DS2 copies once they exist.
Observed in the whole-cycle test, on copies, with each "play" written by the game's writer:

| Step | Souls in the master | Launcher points |
|---|---|---|
| Create MWP (DS3 slot 1, SL 17) | 0 | p0 |
| DS3 launch (written over itself; in the `dsc` run of section 8 the writer reported one changed byte, the last-loaded slot), play +1000 souls and STR +1 / SL +1, read back | 1000 | p0 + 1 |
| DSR launch: slot 6 created, written (the slot holds 1100 souls: 100 added by the soul-value conversion of DS3 soul items, migration.md 1.0); play +2000, read back ("3100 held, 100 of them added by the soul-value conversion": taken out again) | 3000 | p0 + 2 |
| DS2 launch: slot 5 created, written; play +4000, read back | 7000 | p0 + 3 |
| DS3 launch (stale: written over) | DS3 slot reads 7000 souls, SL 17 + 3 | |

## 6. Online rule: `OnlineGuardStep`

It runs before the save write: `AddLaunchSteps` registers it first, so a refused launch writes nothing (observed:
`The_guard_runs_before_the_save_write_so_a_refused_launch_writes_nothing`).

- The route comes from the caller: the Multiplayer tab's mode, either `Retail`, `SeamlessCoop` or `PrivateServer`.
- **Guarded**: a master exists (in this flow every launch writes it into the save), or the launcher has ever written this
  game's save (a sync record whose written hash differs from the original, or, since the verify pass, a sync record that
  cannot be read, as `OfflineGuardStep.LauncherWrittenFrom` does).
- A guarded `Retail` start is refused unless `offlineConfirmed(game)` is true. The message says how: "put Steam in offline
  mode, or start it with Seamless Co-op or the private server". A probe that throws counts as online (observed).
- `SteamOfflineMode.IsOffline(steamRoot)` reads `Steam\config\loginusers.vdf`: the most recent user's `"WantsOfflineMode"
  "1"`. **Inferred**: this is the file Steam writes for "Go Offline...", known from community tools. It has not been
  checked on Michael's PC, and it tells how Steam was last started, not whether it is connected now. The call site does
  **not** use it: it feeds the step from `OfflineGuardStep` (offline-guard.md: running client, signed-in user,
  `WantsOfflineMode`), section 9. `SteamOfflineMode` stays for `dsc` and the tests.
- With no master and no launcher write, DS3 starts normally: Michael's own character, created in the game, is not modded
  yet (inferred; provision-ds3.md item 4 also says "the simplest rule is offline or private for all three games").

## 7. The provisioner contract (for the integration)

```csharp
public interface ISlotProvisioner
{
    bool Supports(Game game);
    ProvisionResult Provision(ProvisionRequest request);
}
public sealed record ProvisionRequest(Game Game, string InputPath, string OutputPath, string MasterName, string? ClassName = null);
public sealed record ProvisionResult(bool Ok, int Slot, IReadOnlyList<string> ChangedEntries, string? TemplateId,
    IReadOnlyList<string> Checks, IReadOnlyList<string> Warnings, IReadOnlyList<string> Problems);
```

- Read `InputPath`, never write it. Write the whole result to `OutputPath`.
- Exactly one empty slot gets a character. `Slot` is the reader's number (DSR and DS2 1-10, DS3 0-9).
- `ChangedEntries` are the BND4 entry names that differ. They must equal what differs and stay inside
  `ProvisionChecks.AllowedEntries`.
- Return a refusal instead of throwing: no template, all slots full, a template that fails validation.
- `ClassName` is the master's DS3 class, for a provisioner that picks a template class (provision-ds2.md R2: a Sorcerer
  template refuses masters with INT below 14).

Connect Core's provisioners (provision-dsr.md, provision-ds2.md: `DsrSlotProvisioner`, `Ds2SlotProvisioner`) with an
adapter class in Launcher.Model. Core's types share these names (`DSCollection.Core.Games.ISlotProvisioner`,
`ProvisionResult`, `SlotProvisioners`), so the adapter file needs `using` aliases. The adapter the verify pass ran (test
code, not kept in the tree) passed every check on copies of Michael's saves (observed):

```csharp
public sealed class CoreSlotProvisioner(string? templateRoot = null) : ISlotProvisioner   // using CG = DSCollection.Core.Games;
{
    public bool Supports(Game game) => game is Game.Dsr or Game.Ds2;   // DS3 is the home game
    public ProvisionResult Provision(ProvisionRequest r)
    {
        var res = new CG.SlotTemplateStore(templateRoot).Provision(r.Game, r.InputPath, r.OutputPath, captureFromSave: false);
        return new ProvisionResult(res.Ok, res.Slot ?? -1, res.ChangedEntries, res.TemplateId, res.Checks, res.Warnings,
            [.. res.Problems, .. res.AskUser is { Length: > 0 } a ? [a] : Array.Empty<string>()]);
    }
}
```

`captureFromSave: true` was used in the run (it takes HAVAL / "test" as the template without asking). The launcher
should ask once (`ProvisionAsk.ConfirmTemplate`, provision.md) and only then capture; that question has no UI yet (open).
Then:

```csharp
SlotProvisioners.Default = new CoreSlotProvisioner();   // in LauncherRoot._Ready and in dsc's Program.Main, before use
```

`SaveWriteStep` and `ProvisionChecks` do not trust the provisioner's own checks. They keep them in
`SaveWriteReport.ProvisionChecks`.

`CloneProvisioner` (tests only) shows the minimum that already passes the launcher's checks and the existing writers on
Michael's saves (observed): DSR HAVAL (slot 5) into slot 6, and DS2 "test" (slot 3) into slot 5.

- **DSR**: the entry, the occupied flag and the 400-byte record.
- **DS2**: both entries and both title records.

It is **not** a substitute for the real ones. It leaves out the DSR serial, stamp and `+0x49` edits, the DS2 play-time and
death resets, and every template validation, and whether a game loads such a slot is unknown.

## 8. `dsc character`

```
dsc character create <ds3 save.sl2> [--slot N] [--replace] [--dir D]
dsc character status [--dir D]
dsc character sync --game dsr|ds2|ds3 [--save <save.sl2>] [--write] [--dir D]
dsc character readback --game dsr|ds2|ds3 [--save <save.sl2>] [--dir D]
```

`--dir` is the launcher folder (default `%LocalAppData%\DSCollection`). `sync` is a dry run unless `--write`. With
`--write` it **replaces the save in place**, as a launch does: backup, checks, atomic replace. That is unlike `dsc write`,
which only writes new files. A save under `data/saves/` is refused ("never written"). Exit codes are the writing commands'
codes: 0, 1 usage, 2 not found, 3 unreadable, 4 no such slot, 5 refused.

Transcript (observed): `scratch/onechar/run-dsc.sh`, output `scratch/onechar/transcript.txt`, on copies in
`scratch/onechar/games`. Condensed:

```
$ dsc character create games/DS30000.sl2
  --slot 0  [1] MP, SL 9, Knight, 0:08:16
  --slot 1  [2] MWP, SL 17, Warrior, 4:31:43
  --slot 2  [3] MP, SL 9, Knight, 0:03:40                                    [exit 0]
$ dsc character create games/DRAKS0005.sl2 --slot 4
DRAKS0005.sl2 is a DSR save: the character is created in DS3 (the launcher makes the DSR copy itself)   [exit 5]
$ dsc character create games/DS30000.sl2 --slot 1
'MWP' (Warrior, SL 17, DS3 slot 2 of DS30000.sl2) is your character now. ...  [exit 0]
$ dsc character create games/DS30000.sl2 --slot 0
there is already 'MWP'. There is only one character: creating 'MP' replaces it. ...   [exit 5]
$ dsc character sync --game dsr --save games/DRAKS0005.sl2
REFUSED: 'MWP' has no DSR copy yet, and this launcher cannot create a DSR character (no slot provisioner for DSR is connected)   [exit 5]
$ dsc character sync --game ds3
OK: dry run: would write 'MWP' into DS3 slot 2 of DS30000.sl2 (34 item(s) written, 0 in the DS3 vault, 0 lossy step(s)); every check passed; nothing was changed   [exit 0]
$ dsc character sync --game ds3 --write
OK: wrote 'MWP' into DS3 slot 2 of DS30000.sl2 (...); Continue loads it; backup 20261030-..._DS30000.sl2   [exit 0]
$ dsc character readback --game ds3
OK: read back DS3 slot 2: no changes; ...                                    [exit 0]
$ dsc character sync --game ds3 --write --save data/saves/DS30000.sl2
... is one of the repo's reference saves (data/saves), which are never written   [exit 5]
```

The DS3 write of MWP over itself changed one byte: the last-loaded-slot field in `USER_DATA010`. The writer's check
reports "1 byte(s) changed"; the copy's SHA-256 went from `0eb0694d` to `9124c3e1`. Michael's real saves were not
written: `48b28c5c` / `8a8ad45d` / `0eb0694d` / `87828fcd` before and after.

Slot numbers: `--slot` is the reader's number (DS3 0-9). The messages give the load-screen position (DS3 `--slot 1` =
"slot 2"), as everywhere else in the launcher.

## 9. Call sites (inventory/UI thread)

None of this is in the Godot project yet. It cannot be built here (not compiled; the names come from the current
`LauncherRoot.cs`, `InventoryScreen.cs` and `UiSettings.cs`). They **replace** the call-site lines in
[`launcher-save-sync.md`](launcher-save-sync.md) section 6: use these, not those.

**Round 4:** use [`../round4-results.md`](../round4-results.md), "Call site", instead of the `_Ready` lines below. It does
the same with one call, `LauncherWiring.Install`, plus `LauncherWiring.UseBooter` for the boot DLL, and adds the
ConfirmTemplate dialog. The rest of this section (travel gating, the home page, the inventory) still applies.

### `src/DSCollection.Launcher/UI/LauncherRoot.cs`

Usings:

```csharp
using DSCollection.Core.Launch;
using DSCollection.Core.Online;
using DSCollection.Core.Saves;
using DSCollection.Launcher.Model.OneCharacter;
```

Fields, next to `GameLauncher _launcher = null!;`:

```csharp
    CharacterStore _characters = null!;
    OneCharacterService _oneChar = null!;
    SaveWriteStep _saveWrite = null!;
    ReadBackStep _readBack = null!;
```

In `_Ready`, right after `multiplayer.Initialize(MultiplayerOptions(_settings));`, because the guards need the hub. The
steps run in the order they were added, after `PendingLoadoutStep`. **The online guard is the guard thread's
`OfflineGuardStep`** (offline-guard.md section 5 a, b, d: it judges the starter that will really run, and Steam's real
state). These lines take its call site as it is and add the one-character steps after it; where offline-guard.md and an
older version of this page differ, offline-guard.md wins:

```csharp
        _characters = new CharacterStore();
        _offline = new OfflineGuardStep(                                       // offline-guard.md 5a, unchanged
            steam: () => SteamOnlineState.Probe(_settings.SteamRoot),
            launcherWritten: OfflineGuardStep.LauncherWrittenFrom(_characters),
            starterOverride: async (game, ct) =>
            {
                var mode = multiplayer.Hub.ModeFor(game);
                if (mode == OnlineMode.Offline) return null;                   // retail: Steam must be offline
                var start = await multiplayer.Hub.PrepareLaunchAsync(game, ct);
                if (start == null) return null;                                // co-op not available: retail, guarded
                return new OffServerStarter(
                    mode == OnlineMode.SeamlessCoop ? OffServerRoute.SeamlessCoop : OffServerRoute.PrivateServer,
                    $"{mode} launch", () => start());
            });
        _launcher.AddStep(_offline);
        _oneChar = new OneCharacterService(_characters, SlotProvisioners.Default);
        _saveWrite = _oneChar.AddLaunchSteps(_launcher,                       // offline-guard.md 5c: fed from the guard
            route: g => _offline.LastResult(g)?.Basis switch
            {
                OfflineBasis.SeamlessCoop => LaunchRoute.SeamlessCoop,
                OfflineBasis.PrivateServer => LaunchRoute.PrivateServer,
                _ => LaunchRoute.Retail,
            },
            offlineConfirmed: g => _offline.OfflineConfirmedFor(g));
        _readBack = _oneChar.ReadStep();
        _launcher.StarterOverride = _offline.StarterOverride;                 // offline-guard.md 5b
```

Field next to `GameLauncher _launcher = null!;`: also `OfflineGuardStep _offline = null!;`. In the `Booter` lambda use
offline-guard.md 5d (`OfflineConfirmed = _offline.OfflineConfirmedFor(game)`).

Why (verify pass, V6): an earlier version of this page passed `offlineConfirmed: g => _ui.PlayOffline || ...` and took the
route from `Hub.ModeFor`. A checkbox is not a detection: ticked once, it lets a modded character start retail while Steam
is online. And the mode is what Michael asked for, not what starts: the current `StarterOverride` returns null when
Seamless Co-op cannot be prepared, and the default starter is then the retail one. With the route from
`OfflineGuardStep.LastResult` (the starter that will run), a null start is `Retail` and needs Steam offline in both guards.
`OnlineGuardStep` stays as a second, one-character-aware guard after it: a launch needs both to pass, so together they
are never more permissive than `OfflineGuardStep` alone.

In `TravelAsync`, replace the two lines `var outcome = await _launcher.LaunchAsync(request);` and
`_curtain.Finish(outcome);`:

```csharp
            var launchedUtc = DateTime.UtcNow;
            var outcome = await _launcher.LaunchAsync(request);
            _curtain.Finish(outcome);
            if (outcome.Started)
                _ = PostExit.RunAfterExitAsync(request, outcome, [_readBack], launchedUtc).ContinueWith(t =>
                    Callable.From(() =>
                    {
                        GD.Print(t.IsCompletedSuccessfully ? string.Join("\n", t.Result) : $"read-back: {t.Exception?.GetBaseException().Message}");
                        _ = _roster.RefreshAsync(a => Callable.From(a).CallDeferred());
                        RefreshCharacterState();
                    }).CallDeferred());
```

Gate travel on the state, at the top of `TravelAsync`, after `if (_launching) return;`:

```csharp
        var st = _oneChar.Status();
        if (st.State == OneCharacterState.NoCharacter && game != Game.Ds3)
        {
            _home.ShowMessage("Create your character in Dark Souls III first, then choose it here.");
            return;
        }
```

New method: the home page's character state.

```csharp
    void RefreshCharacterState()
    {
        var st = _oneChar.Status();
        if (st.State == OneCharacterState.NoCharacter)
        {
            string? ds3 = SaveLocations.Pick(Game.Ds3, _settings.For(Game.Ds3).SavePath, SaveLocations.Scan(Game.Ds3), includeModSaves: true)?.Path;
            _home.ShowCreateCharacter(ds3 == null ? [] : _oneChar.Candidates(ds3), (slot) => CreateCharacter(ds3!, slot, replace: false));
        }
        else _home.ShowCharacter(st);   // name, souls, st.Games[i].Line; DSR/DS2 travel enabled
    }

    void CreateCharacter(string ds3Save, int slot, bool replace)
    {
        var r = _oneChar.Create(ds3Save, slot, replace);
        _home.ShowMessage(r.Message);
        RefreshCharacterState();
    }
```

Call `RefreshCharacterState()` at the end of `_Ready`, and in `_Notification` next to the `_roster.RefreshAsync` on focus.
The `_nav.SetCharacter` lines at the end of `_Ready` should show `st.Name` and not `_roster.Home`. The roster shows the
newest DS3 slot, which is not necessarily the master.

### `src/DSCollection.Launcher/UI/Shell/HomePage.cs` (new members, inventory/UI thread)

- `ShowCreateCharacter(IReadOnlyList<CharacterSummary> list, Action<int> choose)`: the list (name, SL, class, play time),
  the newest play time preselected, a **This is my character** button calling `choose(slot)`. With an empty list:
  "Start DS3 and create your character there." The DSR and DS2 travel buttons are disabled; DS3 is enabled.
- `ShowCharacter(OneCharacterStatus st)`: one line per game from `st.Games[i].Line`. For a `LegacyMaster`, also
  `st.Summary`, which suggests starting over from DS3.
- `ShowMessage(string)`: a toast or status line.

### `src/DSCollection.Launcher/UI/Shell/SettingsPage.cs` and `UiSettings.cs`

- No "I play offline" setting (verify pass, V6): the guard must detect offline, not be told. Show
  `SteamOnlineState.Probe(_settings.SteamRoot).Summary` next to the Steam folder instead (offline-guard.md 5e).
- **Character** section: **Start over with another DS3 character**. It shows the same list, then a confirmation, then
  `CreateCharacter(ds3Save, slot, replace: true)`. The confirmation text is in section 1.

### `src/DSCollection.Launcher/UI/InventoryScreen.cs`

- `RequestFor(game)`: for DSR and DS2 pass `Slot = null`. The step ignores it anyway; null keeps the log clean. For the
  loadout to apply, the inventory must show the **linked** slot. Use `new CharacterStore().Load()?.Links[game].Slot` and
  `SaveSyncRecord.Load(LauncherSettings.DefaultDirectory, game)?.SavePath`. For a game with no copy yet there is no loadout
  to edit, so show the master's items instead.
- Hide the slot picker for all three games once a master exists.
- `LaunchAsync`: route through the shell's `TravelAsync`, or add the same `PostExit` lines.

## 10. Tests

`tests/DSCollection.Launcher.Model.Tests/OneCharacter/` uses `SaveSyncFixture`: copies of `data/saves` in temp game
folders, and it checks the four real saves' SHA-256 at the end of each test. Run: `dotnet test --filter OneCharacter`
(about 10 s). All of these are observed, 26/26 (17 of this thread, 9 of the verify pass):

| Test | Shows |
|---|---|
| `Create_from_a_ds3_slot_makes_the_one_master_and_writes_no_save` | origin DS3 slot 1, DS3 link only, `sync-ds3.json`, the save SHA-256 unchanged, status `Ready` |
| `Only_one_master_a_second_create_needs_replace_and_the_old_one_is_archived` | refused without replace; with it, the archive holds the old `character.json`, `one-character.json` and `sync-ds3.json`, and `backups\character\` has the old file |
| `The_character_is_created_in_ds3_only` | a DSR save and an empty DS3 slot are refused |
| `Without_a_master_ds3_starts_as_it_is_and_dsr_and_ds2_are_refused` | no import from DSR; both saves unchanged |
| `A_dsr_launch_creates_the_slot_writes_the_master_into_it_and_marks_it` | the selected MIKEBTC slot is ignored; slot 6 is created and written; Michael's 5 DSR characters read identically; `provisioned` is recorded; the backup has 5 characters; a second launch provisions nothing |
| `Whole_cycle_souls_and_levels_earned_in_every_game_flow_into_the_one_master` | section 5 |
| `A_launch_that_names_no_save_finds_the_games_save` | `FindSave` is used; with none, the abort message |
| `With_no_provisioner_a_game_without_a_copy_is_refused_and_nothing_changes` | `NoSlotProvisioner` |
| `A_provisioned_file_that_touches_another_slot_is_rejected` | container check; the file goes to `rejected\ds2\`; no sync record |
| `A_provisioner_that_creates_nothing_is_rejected` | the "holds a character now" check |
| `A_launcher_copy_deleted_in_game_is_made_again` | the deleted DSR copy is provisioned again into slot 6 |
| `Dry_run_provisions_writes_and_checks_temp_files_only` | no backup, no record, save and `character.json` unchanged |
| `OnlineGuardTests` (5) | the route and offline rules, the step order, the `loginusers.vdf` parse; an unreadable sync record is guarded (verify pass) |
| `OneCharacterVerifyTests` (9, verify pass) | V1-V5 of the verify-pass table, the clone provisioner passing the new range check, a throwing provisioner, a DS3 launch naming another DS3 file, a replace leaving the old copy alone |

**Verify pass** (observed, `/tmp/work-onecharv`): Launcher.Model **113 passed, 0 failed** (with the offline-guard thread's
tests in the same tree); Core `Cli` tests 5/5. The full Core suite was not re-run (it fills the shared disk).

**Full suite** in the work copy `/tmp/work-onechar`, `dotnet test DSCollection.slnx` (observed, before the verify pass):

- Launcher.Model: **74 passed, 0 failed** (the 57 before, plus these 17). This held in 10 of 11 runs. One run, right
  after a rebuild, had 7 failures, which I could not see and could not reproduce in 10 more runs, 6 of them after a
  `--no-incremental` rebuild. The likely cause is the disk (inferred): `/` was 93% full with 2.8 GB free, shared with
  other threads, and every save test copies about 30 MB of saves into its own temp folder.
- Core: **198 passed, 4 failed** of 202:
  - `ItemCatalogTests.CatalogFilesAreUpToDate`;
  - `ItemStandardTests.NativeItemsWaitInTheStashAndProgressionRingsStayGameBound`;
  - two random `DsrWriterTests`.

**These 4 are not caused by this thread** (observed). A pristine copy of the tree (`/tmp/work-onechar-base`, no change of
mine) fails the same two catalog tests, plus DSR writer tests (4 in one run, and `NoOp...` passed when it was re-run
alone).

- Cause of the two catalog tests (inferred): HEAD `e13f83e`, "Item standard update from the item-standard thread",
  renamed `ring.ds2.king-s-ring` to `world.ds2.king-s-ring` and did not regenerate `data/items/unmapped.tsv`.
- Cause of the DSR writer failures: not investigated; they vary between runs.
- The "259 pass" in the brief predates that commit.

## 11. Needs in-game check

1. Everything in provision-dsr.md, provision-ds2.md and provision-ds3.md "Needs in-game check": that a provisioned slot
   shows and loads at all. That is the real provisioner's check, not this layer's.
2. DSR: Continue loads the launcher's slot 6 once the real provisioner sets the stamp and `+0x49`. The test clone was
   refused last-played (observed), so the auto-boot cannot rely on Continue for DSR until then.
3. Steam's `WantsOfflineMode`: start Steam with "Go Offline...", check `loginusers.vdf`, then go online again and check that
   the flag is cleared (inferred behaviour).
4. A guarded retail launch really does not start the game (`OnlineGuardStep` abort, then the curtain shows the message).

## 12. Open items

- **Round 4:** the two items below on the provisioner and the template confirmation are closed in Launcher.Model and
  `dsc` (`CoreSlotProvisioner`, `ConfirmTemplate`, `dsc character template`); the Godot dialog is still to be built
  (round4-results.md).
- **No real provisioner yet** (observed before round 4). Until the integration, a master that is not in DSR or DS2 cannot get there. The
  legacy "write over a throwaway slot" path exists only with `OneCharacter` null, so Michael can no longer use it from the
  one-character UI. On purpose: it would make him pick DSR and DS2 slots.
- **Online modes play another file** (inferred, carried over from launcher-save-sync.md 9). Michael's rule pushes online
  play to Seamless Co-op and the private server. Those play `<save>.co2`/`.dscol` (Seamless) or `.ds3os` (private
  server), not the `.sl2` the master is linked to. Passing `Hub.SavePathFor(game, retail)` as `LaunchRequest.SavePath`
  makes a linked game refuse ("linked to ..."). A per-mode link is needed: either Core `GameLink` keyed by game and file,
  or a launcher rule that moves the link when the mode changes. **Decision for Michael**: one file per game for the one
  character, or both.
- **Old copies after a replace** stay as orphan characters in DSR and DS2 and use up slots. A "remove the old copies"
  action needs a slot-delete in Core (clear the menu flag and record), which nobody has built.
- **DS3 restore** (provision-ds3.md recommendation 3): when the DS3 origin slot is gone, the step aborts ("holds no
  character"). It never re-creates the origin. A restore from `backups\ds3\` needs a `Ds3SlotProvisioner`.
- **Seamless goods in DS3** (provision-ds3.md E9). After one Seamless session, every DS3 write may be refused by
  `Ds3SaveWriter`. In this flow that blocks DS3 and, after the next read-back, everything stale. The owner of
  `Ds3SaveWriter` and `ItemCatalog` must fix it before Seamless is used.
- **`SaveFiles.Detect` on a renamed DSR file** passed to `Create` is refused (correct). A DS3 *Seamless* file (`.co2`) is
  untested here (unknown).
- **`FindSaveOnDisk`** picks the Steam account of the DS3 origin's folder (hex SteamID64 -> account id). Since the verify
  pass it does not fall back to another account (observed in a test with fake folders); with an origin outside an account
  folder it takes the newest save of any account (inferred; `SaveLocations` is unchecked on Windows, core-saves-api.md).
- **A fresh launcher folder is unguarded** (inferred). Both guards know a launcher-written character only from the
  launcher folder (`character.json`, sync records). On a new PC, or after `%LocalAppData%\DSCollection` is deleted, Steam
  Cloud brings back saves the launcher wrote (the DS3 origin slot holds DSR/DS2 items after the first read-back), and a
  plain DS3 start is let through. A marker in the save itself, or a rule "DS3 offline too until a character is created",
  would close it. Decision for Michael.
- **`dsc character` and the launcher are two processes** (inferred). `CharacterStore.Gate` is an in-process lock, so a
  `dsc character sync --write` or `readback` while the launcher writes or reads back can save a master over the other's.
  The save itself is safe (SHA-256 checks before the replace). Run `dsc character` only while the launcher is closed, or
  add a lock file.
- **Template confirmation** (open). Core's provisioners need a stored template, or `captureFromSave` to take one from the
  save (provision.md: the launcher asks once, `ProvisionAsk.ConfirmTemplate`). The adapter in section 7 does not capture
  silently; the question needs a UI and a `dsc` subcommand.
- **A failed sync-record save after a provisioned write** (inferred, pre-existing behaviour of the step): the save and
  `character.json` are written, only `sync-<game>.json` is missing. The copy then lacks its `provisioned` mark, so a later
  in-game delete is not re-provisioned (the step aborts "holds no character" instead; safe).
- **The legacy master.** A `character.json` made by the earlier flow (from DSR, say) keeps working, with status
  `LegacyMaster`. If it has no DS3 link, a DS3 launch needs a DS3 provisioner and is refused today.

## Sources

- **This repo:**
  - [`launcher-save-sync.md`](launcher-save-sync.md) (the steps, files and call site this page builds on);
  - [`provision-dsr.md`](provision-dsr.md), [`provision-ds2.md`](provision-ds2.md),
    [`provision-ds3.md`](provision-ds3.md) (what a provisioner does, the allowed entries, the online rule);
  - [`../migration.md`](../migration.md) (master, links, vaults);
  - [`../round3-results.md`](../round3-results.md);
  - `README.md`, "Safety rules";
  - `src/DSCollection.Core/Launch/AutoBootSettings.cs` (`OfflineConfirmed`, read only);
  - `src/DSCollection.Core/Online/MultiplayerHub.cs` (`ModeFor`, `PrepareLaunchAsync`, `SavePathFor`; read only).
- **Michael's save copies** (`data/saves`, read only). The test copies are made per test in a temp folder; the `dsc` runs
  use copies in `scratch/onechar/games`.
- **Steam `loginusers.vdf` `WantsOfflineMode`**: community-documented Steam client file, not verified here.
