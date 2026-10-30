# Launcher save sync: write before launch, read back after exit

Date: 2026-10-30. Code: this working tree (not committed). Thread: launchstep.

The launcher keeps **one master character** (`character.json`, the Core launcher file `LauncherCharacter`,
[`docs/migration.md`](../migration.md) section 3). Before a game starts, `SaveWriteStep` writes it into that game's save.
After the game exits, `ReadBackStep` folds what was played back into it. Both are built on Core only: `Migrator`
(`Import`, `Plan`, `ReadBackDetailed`), the three writers (`ISaveWriter`) and the readers (`MigrationSaves.Read`).
Nothing in Core, `GameLauncher.cs` or the Godot UI was changed.

Labels follow the REA method used in the other docs: **observed** (seen here, in tests on copies of Michael's saves),
**inferred** (follows from code or docs, not seen), **unknown**. Nobody has run this against a game here: everything about
how a game reacts is inferred or unknown, and listed under "Needs in-game check".

| File | What |
|---|---|
| `src/DSCollection.Launcher.Model/Launch/CharacterStore.cs` | `character.json` and its versioned backups |
| `src/DSCollection.Launcher.Model/Launch/SaveWriteStep.cs` | `SaveWriteStep : IPreLaunchStep`, plus `SaveSyncRecord` (sync-&lt;game&gt;.json), `SaveBackups`, `SaveVerifier` (the launcher's own checks), `LoadoutMapper` (edited loadout to the master), `SaveWriteReport`, `LastPlayedStatus` |
| `src/DSCollection.Launcher.Model/Launch/ReadBackStep.cs` | `IPostExitStep` (new interface), `ReadBackStep : IPostExitStep`, `PostExit.RunAfterExitAsync` (waits for the game to exit, then runs the steps) |
| `tests/DSCollection.Launcher.Model.Tests/SaveSync/SaveSyncTests.cs` | 17 tests: the whole cycle on copies of the real saves, the loadout, failures, the stores (see "Tests") |
| `tests/DSCollection.Launcher.Model.Tests/SaveSync/SaveSyncVerifyTests.cs` | 4 tests added by the review (section 9): souls on a stale slot, the read-back racing a launch, the post-exit process search in any time zone |

## 1. Files on disk

All in the launcher folder, `%LocalAppData%\DSCollection\` (`LauncherSettings.DefaultDirectory`; tests pass a temp
folder to `new CharacterStore(dir)`).

| Path | Written by | What |
|---|---|---|
| `character.json` | `CharacterStore.Save` (only from the two steps) | The master character. Temp file + move, then read back and compared. Format: `dscollection-launcher-character` v1 (Core). |
| `backups\character\character-<utc yyyyMMdd-HHmmss-fffffff>-r<revision>.json` | `CharacterStore.Save` | The version each save replaces. Last **50** kept (`CharacterStore.KeepBackups`). `CharacterStore.Restore(path)` puts one back (backing up the current one first). |
| `backups\<dsr\|ds2\|ds3>\<utc stamp>_<save file name>` | `SaveWriteStep` | A copy of the save as it was before each write, checked byte for byte after copying. Last **20** per game (`SaveWriteStep.KeepSaveBackups`). The fixed-width stamp sorts by time; pruning deletes the oldest. |
| `sync-<dsr\|ds2\|ds3>.json` | `SaveWriteStep`, `ReadBackStep` | `SaveSyncRecord`: save path, reader slot, character name, master revision, SHA-256 before and after the write, the backup path, `lastPlayed` (+ detail), `readBackPending`, last read time and SHA-256, `slotSouls` (the souls the slot held after the last write or read-back; absent in older records). |
| `rejected\<game>\<utc stamp>_<name>` | `SaveWriteStep` | A temp file a writer or the launcher's checks rejected, kept for inspection (never left in the game's save folder). |
| `pending-loadout-<game>.json` | `PendingLoadoutStep` (inventory thread, unchanged) | The edited loadout. `SaveWriteStep` uses `request.Loadout`, which is the same loadout; it does not read this file (an old file from an earlier launch must not be applied). |

Next to the save, only while a write runs: `<save>.dsc-writing` (the writer's output) and, on a rollback,
`<save>.dsc-restoring`. Both are removed on every path (observed: every test checks the game folder holds only the save
afterwards).

## 2. Before launch: `SaveWriteStep` (registered after `PendingLoadoutStep`)

`RunAsync` runs on a worker thread (`Task.Run`), holding `CharacterStore.Gate` (one lock per launcher folder in the
process, shared with `ReadBackStep`) from loading the master to saving it. Every check that fails returns `StepResult.Abort`, so `GameLauncher`
does not start the game, and **the save is not changed** (observed in each failure test: same SHA-256, no stray files).

1. **Load** `character.json` (none yet is fine) and `sync-<game>.json`.
2. **Which save and slot.** The save is `request.SavePath`, else the one in the sync record. The slot is the master's
   linked slot for this game, else `request.Slot`. Refused:
   - a linked game where another slot is selected ("select slot N": writing another slot would leave the progress in the
     linked slot behind);
   - a linked game where another save file is selected than the sync record names;
   - nothing to go on: with no master and no character loaded the step is a no-op (`Done`, the game starts with its own
     save); with a master that is not in this game yet, it aborts and asks for a slot to write over.
3. **Safety before reading:** any of the three games running (one game at a time, see 6), the save missing, the save
   locked (it is opened once with `FileShare.None`; on Windows this fails while the game or a sync client holds it,
   inferred; on Linux .NET's advisory lock made it fail in the test, observed), the save unreadable or a slot that holds
   no character, and a linked slot that holds another character's name (another save or a recreated character).
4. **Read back first** (the master is linked here and current: `link.AtRevision == master.Revision`):
   `Migrator.ReadBackDetailed` on the slot, so progress made since the last write is never written over, even if the
   read-back after exit did not run. A refusal aborts. If the slot is **stale** (the master changed in another game
   since), it is not read back: the plan below brings it up to date, and `Migrator.Plan` itself refuses a stale slot
   that was also played outside the launcher ("changed since the launcher last wrote or read it"). `Plan` compares
   stats and items only, so the step also refuses a stale slot whose souls differ from the record's `slotSouls`
   (observed: `Souls_gained_on_a_stale_slot_outside_the_launcher_are_not_silently_written_over`; before this check the
   souls were written over silently). `SaveWriteStep.DiscardUnsyncedChanges` (default false) skips both refusals, for a
   UI "write over it anyway".
   - **First launch, no master yet:** the selected slot becomes the master (`Migrator.Import` with its starting class).
     Writing it over itself is byte-identical (observed on DSR slot 4).
   - **Master not in this game yet:** it is written over the selected (throwaway) slot; that character's shared gear goes
     to the game's `Displaced` vault (Core rule).
5. **Catch up a missed read-back** of the other two games: a game whose sync record still says `readBackPending` (the
   launcher was closed while it ran) is read back now, before this write. A failure here is a **warning, not an abort**:
   that game's progress is still in its own save, and `Plan`'s stale-slot guard keeps it from being overwritten later
   (observed: `A_missed_read_back_is_caught_up_before_another_game_is_written`).
6. **Apply the edited loadout** (`request.Loadout`, native ids of the slot's items) to the master: `LoadoutMapper` maps each
   equipped record to its master uid through the link's snapshot (`WrittenItems`). A game-bound item (a DS3 covenant) is
   not on the master; the plan re-equips it from the edited loadout (passed as the existing slot's `Equipped`). Slots the
   game does not have, and an empty slot whose master item is vaulted in this game, keep the master's choice (as
   `ReadBack` does). A loadout shown for a slot the master is not linked to (a throwaway character) is not applied.
7. **Plan** (`Migrator.Plan`): target class from the save, `AllowModItems` off only for a DS3 file named `DS30000.sl2`,
   `MakeLastPlayed = true` (`SaveWriteStep.MakeLastPlayed`). A refused plan aborts.
8. **Back up** the save bytes read in step 3 (copy, read back, compare; prune to 20).
9. **Write** `<save>.dsc-writing` with the game's writer. If the writer refuses with a `MakeLastPlayed:` problem, the same
   plan is written again without it and the refusal is recorded (`LastPlayedStatus.Refused`, see 4). Any other refusal
   aborts.
10. **Check** the temp file independently (`SaveVerifier`, the same checks as `dsc`'s `WriteVerifier`): same length, every
    entry's MD5, only the writer's `ChangedEntries` differ and only the allowed ones (DSR `USER_DATA<slot-1>` and `010`;
    DS2 the slot, `000`, `022`; DS3 the slot and `010`), the slot re-read equals the plan (name, stats, SL, souls, held
    items, storage, equipment), every other slot reads as before. A failure moves the file to `rejected\` and aborts.
11. **Replace:** the save's SHA-256 must still be the one read in step 3 (else abort: something else wrote it meanwhile),
    then `File.Move(temp, save, overwrite: true)`, a rename in the same folder (atomic on NTFS and on Linux, inferred
    from the OS documentation; not checked on OneDrive-redirected Documents, where Michael's DSR save is), then the
    save's SHA-256 is compared with the temp file's.
12. **Commit:** `character.json` = `MigrationReport.Committed` (backup first), then `sync-<game>.json` with
    `readBackPending = true`. If `character.json` cannot be saved, the save is **put back from the backup** and the
    launch aborts (observed: `When_character_json_cannot_be_saved_the_replaced_save_is_put_back`), because a save that
    the master does not describe would make the next plan refuse the slot. A sync record that cannot be written is a
    warning only.

The step's message is one line (what was written, counts, last-played, backup name). `SaveWriteStep.LastReport` holds
everything: notes, lossy steps, needs-in-game-check items, the writer's checks and warnings, the launcher's checks.

## 3. After exit: `ReadBackStep` (an `IPostExitStep`)

`PostExit.RunAfterExitAsync(request, outcome, steps, launchedUtc)` waits for the game to exit, then runs the steps in
order and returns one log line per step. `outcome.Process` is used when it is the game's own process; otherwise (Steam
URL, boot DLL, Seamless Co-op: `GameLauncher` returns no process when a `Booter` is set) the game's process is found by
name with `GameProcesses.WaitForNewAsync` (3 minutes). `launchedUtc` is converted to local time first, because
`GameProcesses` compares it with `Process.StartTime` (local) as is (observed: with `TZ=America/New_York` the game was
never found and the read-back was skipped every time). If it is never seen, nothing is read back now; step 2.4 or 2.5
does it before the next launch.

`ReadBackStep`:

1. No master, or the master not in this game: `Done`, nothing to do.
2. The save is the one in `sync-<game>.json` (else `request.SavePath`); the slot is the linked one. A save still locked
   just after exit is tried again (10 times, 1 s apart; `Retries`, `RetryDelay`). A short or missing file is not
   retried. The whole step holds `CharacterStore.Gate`, so a launch made while it retries waits for it instead of
   committing a master that the read-back then overwrites (observed before the lock:
   `A_read_back_still_retrying_after_exit_and_a_launch_do_not_overwrite_each_other` lost the DS2 link).
3. `Migrator.ReadBackDetailed`. A refusal (another character in the slot, stale slot, stats that do not add up) or an
   unreadable save returns `Abort` and leaves `character.json` untouched (observed:
   `Read_back_of_a_broken_save_leaves_character_json_untouched`); the progress stays in the save.
4. Otherwise `character.json` is saved (the previous version goes to `backups\character\`) and the sync record gets
   `readBackPending = false`. It is saved even when nothing changed, because the history (deaths, play time, bosses) is
   refreshed.

It never writes a save.

## 4. Last played (Continue) per game

`SaveWriteReport.LastPlayed` and `sync-<game>.json` `lastPlayed`, for the auto-boot (`docs/research/autoboot.md`, step 1:
the boot DLL presses Continue):

| Game | Result | Status |
|---|---|---|
| DS3 | `Set` (USER_DATA010 +0xFE8) | observed in the tests (writer accepts it); one source, write-ds3.md |
| DS2 | `SetUnconfirmed` | observed accepted; the location is inferred with no source (write-ds2.md) |
| DSR | `Refused` for slots 1-4 of Michael's file, written without it; slot 5 would be `SetUnconfirmed` (byte-identical no-op) | observed (`Whole_cycle...`: DSR slot 4 refused, recorded) |

When it is `Refused`, Continue may load another slot, so the auto-boot cannot rely on it for that launch. What the boot
should do then (warn, or start without auto-boot) is the inventory/auto-boot threads' call; the record is the input. The
optional line is in section 6.

## 5. Failure behaviour

| Case | What happens | Save | character.json | Test |
|---|---|---|---|---|
| Corrupt slot entry (4 KB overwritten after its MD5) | DS3 reader: "section directory ... is not contiguous"; abort | unchanged | not created | observed |
| Truncated save | reader: "Remaining size of stream was smaller..."; abort | unchanged | not created | observed |
| Save locked by another handle | "in use or cannot be opened"; abort | unchanged | unchanged | observed (Linux advisory lock; Windows sharing violation inferred) |
| A game running | abort before anything is read | unchanged | not created | observed (injected `IsGameRunning`) |
| Writer refuses | abort with the writer's problems; the backup made just before is a copy of the untouched save | unchanged | unchanged | observed |
| Writer says Ok but the file is bad | `SaveVerifier` container check fails (MD5 invalid, entry not in ChangedEntries); file moved to `rejected\`; abort | unchanged | not created | observed |
| Other slot / other save than the linked one | abort with what to select | unchanged | unchanged | observed |
| Linked slot holds another character (record missing) | abort, both before launch and in the read-back | unchanged | unchanged | observed |
| Stale slot also played outside the launcher | `Plan` refuses ("changed since the launcher last wrote or read it"); abort | unchanged | unchanged | observed |
| `character.json` cannot be saved after the replace | save put back from the backup; abort | restored, same SHA-256 | not created | observed |
| `character.json` replaced but does not read back | `CharacterStore.Save` puts the previous version back (or removes the new one), then the save is put back | restored | previous | inferred from code (not injectable here) |
| A character.json backup cannot be pruned | ignored (housekeeping); the launch goes on | written | written | inferred from code |
| The save cannot be read back after the replace | save put back from the backup; the message says whether that worked | restored | unchanged | inferred from code |
| Stale slot whose souls changed outside the launcher | abort, says both values | unchanged | unchanged | observed |
| Read-back after exit still retrying while a game is launched | the launch waits for the read-back (gate), then catches nothing up | written | both changes kept | observed |
| `character.json` broken or newer format | abort; the file is left for the user to fix or restore | unchanged | unchanged | observed |
| Save changed between read and replace | abort ("is the game or a cloud sync running?") | not replaced | unchanged | not tested (inferred from code) |
| Process killed during the move | the rename is all-or-nothing (inferred); the backup in `backups\<game>\` is the way back | old or new, not mixed (inferred) | old | not testable here |

Known limits (inferred from the design, not bugs found):

- Two different saves of the same game holding characters with the **same name** (DS30000.sl2 and BonfireCollection.sl2
  both have MWP and MP) cannot be told apart once the sync record is gone. With the record (the normal case) the other
  file is refused.
- Progress made in two games without a read-back in between (both played outside the launcher) cannot both be merged:
  the first read-back makes the other slot stale, and its launch is then refused until the slot is dealt with by hand.
  The "one game at a time" rule and the catch-up in 2.5 make this need outside play.

## 6. Call site (inventory thread: `src/DSCollection.Launcher/UI/LauncherRoot.cs`)

`GameLauncher` has no post-exit hook and is not changed. The launcher adds these lines (not added here; the Godot project
cannot be built in this environment).

Fields, next to `GameLauncher _launcher = null!;`:

```csharp
    CharacterStore _characters = null!;
    ReadBackStep _readBack = null!;
```

In `_Ready`, right after `_launcher.AddStep(new PendingLoadoutStep());`:

```csharp
        _characters = new CharacterStore();
        _launcher.AddStep(new SaveWriteStep(_characters));
        _readBack = new ReadBackStep(_characters);
```

In `TravelAsync`, replacing the two lines `var outcome = await _launcher.LaunchAsync(request);` and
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
                    }).CallDeferred());
```

`InventoryScreen.LaunchAsync` also calls `_launcher.LaunchAsync`; it needs the same three `PostExit` lines (or should
route through the shell's `TravelAsync`).

Optional, in the `Booter` lambda before `booter.BootAsync`, to skip auto-boot when Continue is not known to load the
character:

```csharp
                if (SaveSyncRecord.Load(LauncherSettings.DefaultDirectory, game) is { LastPlayed: LastPlayedStatus.Refused })
                {
                    start();
                    return "Started normally: the save writer could not make this slot the one Continue loads.";
                }
```

The inventory screen should show the **linked** slot for a game the master is in
(`new CharacterStore().Load()?.Links[game].Slot`, and `SaveSyncRecord.Load(...)?.SavePath`), because a launch with
another slot of that game selected is refused (2.2).

## 7. Tests (`tests/DSCollection.Launcher.Model.Tests/SaveSync/SaveSyncTests.cs`)

The save tests copy `data/saves` into a temp folder per test (one "game folder" per save, plus a stand-in for
`%LocalAppData%\DSCollection`) and skip when `data/saves` is absent (`[SavesFact]`). Each checks at the end that
Michael's four real saves have the same SHA-256 as at the start. Run: `dotnet test --filter SaveSync` (about 7 s).

| Test | What it shows (all observed, 17/17 pass) |
|---|---|
| `Whole_cycle_dsr_to_ds3_play_read_back_to_ds2_and_home_loses_nothing` | DSR MIKEBTC (slot 4) becomes the master on the first launch, byte-identical, last-played refused and recorded. Read-back after exit: no change. DS3 (BonfireCollection slot 2): written, Continue set. "Play" in DS3 with the writer: souls 12345, STR +1 / SL +1, Battle Axe +2 -> +3, a Dagger picked up. Read-back: souls, axe level, the Dagger and one launcher point arrive, `character.json` backed up. DS2 slot 3: written; every master item is in DS2 or the DS2 vault. Home to DSR (stale, written over): STR +1, SL +1, souls 12345, Battle Axe +5/15, the Dagger, every other item and the equipment as before. |
| `Edited_loadout_is_applied_to_the_master_and_written_and_progress_is_read_back_first` | Helmet taken off in the loadout: the master's head slot is empty and DS3 slot 1 is written without it. Souls changed in the save are read back on the next launch (no post-exit step), and the helmet goes back on. |
| `A_missed_read_back_is_caught_up_before_another_game_is_written` | DS3 souls never read back after exit are read back before the DS2 write and arrive in DS2. |
| `Corrupt_save_...`, `Locked_save_...`, `A_running_game_...`, `Writer_refusal_...`, `A_written_file_that_fails_...`, `Another_slot_than_the_linked_one_...`, `A_linked_slot_that_holds_another_character_...`, `Slot_played_outside_the_launcher_while_stale_...`, `When_character_json_cannot_be_saved_...`, `Read_back_of_a_broken_save_...` | Section 5. |
| `Nothing_loaded_and_no_master_is_a_no_op`, `Character_store_keeps_versioned_backups_...`, `Broken_character_json_...`, `Save_backups_keep_the_last_twenty_per_game` | The stores, no saves needed. |

Full suite in the work copy (observed): `dotnet test DSCollection.slnx` 147 Core + 44 Launcher.Model (the 27 before + these
17), 0 failed. After the review (section 9), in its own work copy: 160 Core + 48 Launcher.Model, 0 failed (observed). The Core count is the work copy's snapshot of the tree, which other threads were adding to.

**Defect found on the way (observed, worked around here, not fixed in Core):** the Launcher.Model build output has a
`data\ref\` folder holding only `paramdefs\` (the csproj copies the DS3 paramdefs). `Ds3ItemNames` takes the first
`data/ref` folder it finds upwards, so with default constructors the DS3 writer knew no Bonfire Collection row and refused
every mod item ("base row 56390000 is neither a DS3 weapon row nor a DS2-in-DS3 mod row"). `SaveWriteStep.DefaultWriter`
now passes the folder that holds `ds2-weapon-rows.tsv`. The same trap applies to any other `Ds3ItemNames()` in the
launcher process (the Godot build's output layout is unknown here).

## 8. Needs in-game check

1. A launch from the launcher, end to end: the written slot loads in each game (the writers' own list:
   `docs/milestone2-results.md`, "Needs in-game check").
2. Continue loads the written slot in DS3 and DS2 (`lastPlayed` `Set` / `SetUnconfirmed`).
3. The read-back after exit sees the game's final save (the game has flushed it when its process is gone: inferred).
4. Replacing the save while Steam Cloud or OneDrive watches the folder: whether either restores the old file or
   makes a conflict copy (unknown).
5. Whether a game holds its save open with sharing that makes the lock probe fail while it runs (inferred yes; the
   running-game check covers it either way).

## 9. Review (adversarial verification, same day)

A second agent re-ran everything in its own copy (`/tmp/work-verify-launchstep`) and tried to break it. The 17 tests
and the claims above reproduced (observed: 44/44, Michael's four saves still 48b28c5c / 8a8ad45d / 0eb0694d / 87828fcd).
No file outside this thread's own was changed; `GameLauncher.cs` and the rest of Launcher.Model are as at HEAD.

**Fixed** (each reproduced first by a failing test, then passing):

1. *Souls lost on a stale slot* (observed). DS2 played outside the launcher for souls only (99999), master moved on in
   DS3 (4242): the next DS2 launch wrote 4242 over 99999 with no warning, because `Migrator.Plan`'s
   `UnsyncedChanges` compares stats and items, not souls. Now refused (section 2.4) via `SaveSyncRecord.SlotSouls`.
2. *Read-back after exit raced a launch* (observed). With the DS3 save still locked after exit, `ReadBackStep` retried
   while a DS2 launch committed; the read-back then saved its older master over it: `character.json` lost the DS2 link
   (DS2 slot written, master not linked: the next DS2 session would not be read back). Now both steps hold
   `CharacterStore.Gate`.
3. *Post-exit never found the game west of UTC* (observed with `TZ=America/New_York`). Fixed in `PostExit` (section 3).
4. *Save replaced, then an exception* (inferred from code). An IOException reading the save back after the move went to
   `RunAsync`'s catch, whose message says the save was left as it was, with `character.json` not updated; and the
   "did not read back" path said "restored" without checking. Both now restore and say whether that worked.
5. *`character.json` half-committed* (inferred from code). `CharacterStore.Save` threw after the move when pruning an old
   backup failed (a file open on Windows), so `SaveWriteStep` restored the save while the new `character.json` stayed:
   master and save disagreed. Pruning is now best-effort, and a failed read-back check puts the previous file back.
6. A truncated save was retried 10 times (10 s) after exit as if locked; now refused at once.

**Still open** (not fixed here):

- *Online modes write a different save* (inferred from code). `MultiplayerHub.SavePathFor` maps the retail save to
  `<name>.dscol` (Seamless Co-op) or `.ds3os` (private server), but the request carries the retail `.sl2`: the sync
  writes and reads back the retail file while the game plays the other. The call site should pass
  `Hub.SavePathFor(game, retail)` as `LaunchRequest.SavePath`; switching modes then changes the file, which a linked
  game refuses ("linked to ..."), so the link needs one file per mode or a relink rule. The inventory/online threads' call.
- *`Ds3ItemNames()` with defaults in the launcher process* (observed in the test build): the first `data/ref` upwards
  holds only `paramdefs`, so mod-row names are missing (`CharacterLoader` in Launcher.Model, `Ds3SaveReader`,
  `Ds3SaveWriter` defaults). Only the writer is worked around here; reading Michael's Bonfire save and a written slot
  decoded identically with both folders (observed), so the readers lose names, not ids. Fix in Core (`RepoPaths` should
  look for the file it needs, not the first `data/ref`) or in the csproj copy.
- *A missed read-back of another game only warns* (decision kept). A transient failure (save locked by a sync client)
  lets this game be written; if this game is then played and read back, the other slot turns stale and its progress
  can only be kept by hand (the stale-slot refusals now stop it being overwritten silently). Making it an abort for an
  IO failure would be safer; it is Michael's call.
- *Save backups are pruned per game, not per file*: DS30000.sl2 and BonfireCollection.sl2 share `backups\ds3\` and the
  last 20 across both are kept.
- `SameCharacter` accepts a slot name that is a prefix of the master's ("MIKE" for "MIKEBTC"); `Plan`'s snapshot check
  is the real guard.
- `Migrator.Plan` (Core) should compare souls in `UnsyncedChanges` (needs written souls on `GameLink`); the record check
  here covers the launcher only, and only records written after this review.

