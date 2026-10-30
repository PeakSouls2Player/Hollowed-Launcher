# Round 4: one character, connected end to end

Date: 2026-10-30. Code: this working tree (not committed; HEAD is `e13f83e`). Labels: **observed** (seen in files, tests
or runs here), **inferred** (derived from code or a rule nothing has confirmed), **unknown**. Nobody can run the games
here.

**Michael's decision (2026-10-30).** There is only one character. It is created in DS3, the home game, and the launcher
keeps the DSR and DS2 copies of it in sync behind the scenes. Michael never manages three saves and never creates a
character in DSR or DS2 himself. A character the launcher wrote is never launched on FromSoftware's servers: offline, or
the Seamless Co-op / private-server path only.

Round 4 merged four verified threads:

- **provision**: Core slot provisioners;
- **onechar**: the one-character flow in Launcher.Model;
- **guard**: the offline guard;
- **items**: item standard round 4.

This document is the integration run on the merged tree. It connects the pieces and checks them together.

## Summary

| What | Result (observed unless noted) |
|---|---|
| Build | `dotnet build DSCollection.slnx --no-incremental`: **0 errors**. Warnings outside `vendor/`: CA1416 x2 (`src/dsc`, Windows-only `BootCommand`, as in round 3), CS8619 x2 (`OfflineGuardStepTests.cs:149`, the guard thread's test) and xUnit2029 x2 (`ItemStandardUpdateTests.cs:92`, the items thread's test). None comes from the round 4 code. |
| Tests | `dotnet test DSCollection.slnx`: **363 passed, 0 failed, 0 skipped**. Core 235, Launcher.Model 128. Before the integration the tree had 351 tests, 1 failing (`SaveFilesTests.A_dsr_slot_that_overflows_the_reader_does_not_hide_the_others`, fixed by the items thread's pending test patch). New: 9 Launcher.Model tests (`Round4/`) and 3 Core tests (`HoldCapAndVersion2Tests`). |
| Core provisioner connected | `CoreSlotProvisioner` is the default in the launcher and in `dsc character`. Through `SaveWriteStep` it makes **byte-identical** files to Core's `NewSlotWriter`: DSR slot 6 `01e3ba12`, DS2 slot 5 `5b67446a`. These are the provision thread's master examples, which its verifier checked independently. Asserted in a test, and seen again in the `dsc` run. |
| Guard and Booter connected | `LauncherWiring.Install` registers the offline guard, then the online guard, then the save write, and sets the guard's `StarterOverride`. `UseBooter` hands the boot DLL `AutoBootSettings.DefaultFor(game) with { OfflineConfirmed = guard.OfflineConfirmedFor(game) }` (offline-guard.md 5d). Tested on a real `GameLauncher` with fake Steam and fake starts. |
| Whole loop on copies (create from DS3 MWP; DS3 -> DSR (new slot) -> DS2 (new slot) -> DS3 -> DSR, with play, read-back and an online attempt) | **pass**. The master ends with **every soul** (0 -> 7000), **every level** (launcher points 10 -> 13) and **all three picked-up items**. Each item is in every later game's slot. The links are DSR 6, DS2 5, DS3 1. Every other character of the three saves is unchanged. The Steam-online attempt was refused before anything was written. Two runs gave byte-identical final saves. |
| Migration matrix | **36/39** A -> B, **36/36** round trips byte-identical, **14/14** chains home byte-identical. `results.json` is **byte-identical** to the items thread's patched run (`scratch/items-r4/runs/results-patched.json`). The four round-3 in-game files keep their SHA-256 (`da930387`, `4b2fb45c`, `a2acd6c5`, `c4fa9edc`). |
| `dsc` transcripts | Round 3's 17 commands: the **same exit code on all 17**, and every output save has the same SHA-256. Text changes only in "launcher file format ... v1 -> v2" and the input file's hash. One-character transcript: the same, except that the DSR sync now asks the template question instead of "no slot provisioner is connected". |
| In-game files | `scratch/round4-ingame/` holds three files, made by `dsc character` on copies: DS3 unchanged (`0eb0694d`), DSR with MWP in a new slot 6 (`01e3ba12`) and DS2 with MWP in a new slot 5 (`5b67446a`). Steps and expectations are in its `README.md`. |
| Michael's saves | Never written. SHA-256 before and after every run: DRAKS0005 `48b28c5c`, DS2SOFS0000 `8a8ad45d`, DS30000 `0eb0694d`, BonfireCollection `87828fcd`. |

## 1. What the integration changed

### 1.1 The Core provisioner behind the one-character flow (`Launcher.Model/OneCharacter/`)

**New `CoreSlotProvisioner.cs`.** It implements the launcher's `ISlotProvisioner` over Core's `SlotTemplateStore`, which
calls `DsrSlotProvisioner` and `Ds2SlotProvisioner`.

- `Supports`: DSR and DS2 only. DS3 is the home game, and a DS3 request answers "Create your character in Dark Souls III".
- Templates live in `<launcher folder>\templates\<game>\slot-template.json`. For `%LOCALAPPDATA%\DSCollection` that is the
  same path as Core's `SlotTemplate.DefaultPath`.
- A refusal the player can resolve now carries `ProvisionResult.Question`, a `ProvisionQuestion(Ask, Text, CandidateSlot,
  CandidateName)`. The step copies it to `SaveWriteReport.ProvisionQuestion`, so the UI can show it.
- `TemplateStatus(game, save)` and `ConfirmTemplate(game, save, slot?)` handle the one-time question:
  - The question is "Use DSR slot 5 'HAVAL' (Warrior, 0:00:11 played, 0 bosses) as the starting point ...?".
  - Yes captures the slot and stores it. The save is only read.
  - A played character is refused ("not a fresh character").
  - Capturing without asking is possible only with `captureFromSave` (default: never).
- Exceptions outside Core's own answers become refusals (the contract says "never throws").

**`SlotProvisioners.cs`.**

- `Default` is now an optional override, null by default.
- `SlotProvisioners.For(store)` returns that override when one is set. Otherwise it returns the Core provisioner with that
  launcher folder's templates.
- `OneCharacterService` uses `For(store)` when it is given no provisioner. That covers the launcher and `dsc character`.
  `NoSlotProvisioner` stays for tests and opt-outs.

**`OneCharacterService`.** New members:

- `SaveFor(game)`: the sync record's save, else `FindSave`;
- `TemplateStatus(game, save?)`;
- `ConfirmTemplate(game, save?, slot?)`: refused while a game runs.

**`SaveWriteStep`.** The only change is `SaveWriteReport.ProvisionQuestion`. It is set from the provisioner's result
before the refusal check.

### 1.2 The guard, the one-character steps and the Booter in one call (`OneCharacter/LauncherWiring.cs`, new)

`LauncherWiring.Install(launcher, oneCharacterService, steam, offServer)`:

1. Adds `OfflineGuardStep(steam, LauncherWrittenFrom(store), offServer)`.
2. Adds `OnlineGuardStep`. Its route is `RouteOf(guard.LastResult(g))`: only a start the guard saw as off-server counts.
   Its offline answer is `guard.OfflineConfirmedFor`.
3. Adds the one-character `SaveWriteStep`.
4. Sets `launcher.StarterOverride = guard.StarterOverride`.

This is the order and wiring of offline-guard.md 5a-c and one-character.md section 9. There are also three helpers:

- `OffServerStarterFrom(hub.ModeFor, hub.PrepareLaunchAsync)` is offline-guard.md 5a. Offline mode is a retail start
  (null). An unprepared mode is retail too. A mode this code does not know becomes an unmarked starter, which the guard
  treats as retail.
- `BootSettingsFor(game)` and `UseBooter(launcher, boot)` are offline-guard.md 5d. The settings are taken when the
  start happens, after the guard's last check.
- `ReadBack` is the post-exit step for `PostExit.RunAfterExitAsync`.

### 1.3 `dsc character template` (`src/dsc/CharacterCommands.cs`)

`dsc character template --game dsr|ds2 [--save S] [--slot N] [--accept] [--dir D]` shows the stored template, or the one
question. `--accept` answers yes. `sync` now prints `ask: ...` with the command that answers it. `dsc` takes the Core
provisioner through `For(store)`.

### 1.4 The items thread's pending patches, applied

The items verifier ran these four in its own copy and found that every suite passed (verify report). They are applied as
given:

- `scratch/items-r4/patch/migrator.diff`: hold caps from the standard's `max_num`, and
  `NormalizeKeys -> ItemCatalogUpgrade.UpgradeLauncherFile`. This fixes the double-plan / refusal of a round-3 file with
  Loretta's Bone or Dark Sigil as a master entry (migration.md).
- `launcher-character.diff`: `CurrentFormatVersion = 2`.
- `savefiles-tests.diff`: the DSR noise slot is now `InvalidDataException`.
- `HoldCapAndVersion2Tests.cs`: added to `tests/DSCollection.Core.Tests/Migration/`.

Without them, 1 Core test failed (observed above). With them, all pass, and the matrix equals the verifier's patched run.

### 1.5 Not changed

- The three writers, `WritePlan`, Core provisioners and `NewSlotWriter`.
- `Core/Online`, `Core/Launch` (read only: `AutoBootSettings`), `DSCollection.Server`, `native/`, `deploy/` and the Godot
  project.
- The guard's and the save-sync tests.

## 2. The whole loop on copies (observed)

Test `Round4/OneCharacterLoopTests.Whole_loop_ds3_to_dsr_to_ds2_and_home_with_core_provisioning_keeps_everything`. It uses
a real `GameLauncher` wired by `LauncherWiring`, with Steam offline (fake) and a fake game start. `FindSave` points at the
copies, as `SaveLocations` would on Michael's PC. Each "play" is the game's writer editing the master's slot: souls +N,
STR +1 / SL +1, and one weapon picked up that exists in all three games. Transcript:
`scratch/round4/scenario/transcript.txt`. Final files: `scratch/round4/scenario/final-*.sl2` and `character.json`.

| Step | What happened | Master after |
|---|---|---|
| 0 | `Create(DS30000.sl2, slot 1)`: MWP, Warrior SL 17. The save is only read (SHA unchanged) | 0 souls, 10 points |
| 1 | Travel to DS3: MWP written over itself, "Continue loads it". Play +1000, SL 17 -> 18, picked up **Dagger**. Read back: "new in Ds3: Dagger; souls 0 -> 1000" | 1000, 11 |
| 2a | Travel to DSR (first time): **not started**. The save write asks "Use Dark Souls Remastered slot 5 'HAVAL' ... as the starting point?" The DSR save is unchanged | |
| 2b | `ConfirmTemplate(Dsr)`: "stored dsr-fresh HAVAL 11 s, DRAKS0005.sl2 slot 5, 2783e8c6d452 ...; slot 5 'HAVAL' itself stays as it is" | |
| 2c | Travel to DSR: "created DSR slot 6 and wrote 'MWP' into DSR slot 6". The slot holds the Dagger and 1100 souls (100 from the soul-value conversion). Play +2000, SL 15 -> 16, picked up **Club**. Read back: "souls 1000 -> 3000 (3100 held, 100 of them added by the soul-value conversion)" | 3000, 12 |
| 3 | DS2 the same way: question for "test", yes, then "created DS2 slot 5". The slot holds Dagger and Club, SL 23 (Sorcerer row). Play +4000, SL 23 -> 24, picked up **Mace**. Read back | 7000, 13 |
| 4 | Travel to DS3 with **Steam online**: refused by the offline guard ("would start on FromSoftware's servers with a launcher-written character ... Go Offline ..."). The DS3 save is unchanged, nothing started | |
| 5 | Travel to DS3 (offline): the slot is stale, so it is written over. DS3 slot reads MWP **SL 20 (17 + 3)**, **7000 souls**, with Dagger, Club and Mace | |
| 6 | Travel to DSR again: the **same slot 6**, nothing provisioned. The Mace from DS2 is in the slot. Read back: no changes | 7000, 13 |

At the end the test checks these (all observed):

- souls = start + 7000;
- points = start + 3;
- each picked-up item once in the master;
- links DSR 6, DS2 5, DS3 1;
- status `Ready`, with every copy "up to date";
- every other character of the three saves has its name in its slot;
- no temp file in any game folder;
- the game started 5 times. The two first-time asks and the online attempt never started;
- the boot DLL got `OfflineConfirmed = true` on all 5 starts;
- the four real saves are unchanged.

Two runs gave the same final saves (`6597c63d`, `f18ae2fd`, `d6fccc31`).

Also covered by the `Round4` tests (observed):

- **The first DSR and DS2 copies.** The question names HAVAL (slot 5) and "test" (slot 3). Nothing is written, no record is
  made and no temp file is left. After the yes, the launch makes the exact bytes `NewSlotWriter` makes. The sync record
  has `provisioned: true` and the template id. A second launch provisions nothing.
- **The ask can be skipped.** With `captureFromSave`, the first launch takes HAVAL without asking.
- **A damaged template file** asks `ReplaceTemplate` and writes nothing. Confirming again repairs it.
- **Refused templates.** MIKEBTC (played) is refused as a template, and so is an empty slot or DS3.
- **The wiring order.** The guard comes first, then the online guard, then the save write. The provisioner is Core's.
- **Without a character.** DS3 starts as it is. The boot DLL gets `OfflineConfirmed` false with Steam online and true
  with it offline. DSR is refused ("create it in DS3 first").
- **The off-server mapping.** Offline, an unprepared mode and an unknown mode are all retail. Seamless and the private
  server are off-server.

## 3. Migration matrix (observed)

The run is `EveryCharacterToEveryOtherGameAndBack` in the full suite, writing `scratch/migrations/`.

- **A -> B: 36 of 39 pass.** The 3 others are DS2 slot 4, which is still refused at import (unchanged since milestone 2).
- **A -> B -> A: 36 of 36.** Every back file is byte-identical to the source save.
- **Chains: 14 of 14.** Every `chain/*-home.sl2` is byte-identical to its source save (BonfireCollection for `ds3bc`).
- **Totals as in round 3:**
  - 643 items written;
  - 260 vaulted;
  - 167 kept;
  - 345 displaced;
  - 4 soul stacks converted (300 souls added).
- **Stack-cap lines (6).** Each now names its basis: "Ds3 holds at most 99 (max_num in the item standard)" and "Ds2 holds
  at most 99 (the writer's stack cap)". Plato's Standard Arrows x108 / x118 keep 9 / 19 on the master. The items
  verifier reported these 6 lines (and their check lines) as the only difference from round 3. This run's
  `results.json` is byte-identical to that verifier's.

## 4. `dsc` transcripts (observed)

- **`scratch/round3/run-dsc.sh`** (the 17 milestone-2 commands, re-run):
  - exit codes: 0 x10, 6 x3, 5 x3, 4 x1, all as in round 3;
  - `scratch/cli/transcripts/outputs.sha` is the same as before;
  - text differs in 8 transcripts, each in the "launcher file format ... v2" line and the `--character` input's SHA-256
    (that file is now written as version 2).
- **`scratch/onechar/run-dsc.sh`** (output in `scratch/round4/onechar-transcript.txt`): exit codes and messages are the
  same as the onechar thread's, except one. `character sync --game dsr` now refuses with the template question, not "no
  slot provisioner for DSR is connected".
- **A copy of the `dsc` build outside the repo** (round 3 defect 1) now runs `import` and `character template`. The csproj
  copies `data/items/*.tsv` and the standard (observed).
- **Round 3 defect 2** (a DSR noise slot crashed `dsc`) is fixed by the items thread (`DsrUnreadableSlotTests`).

## 5. In-game test files

`scratch/round4-ingame/` holds `README.md` (exact steps and what Michael should see), `make.sh`, `transcript.txt`,
`games/`, `appdata/` and `show/`. In short:

1. **DSR.** Copy `games/DRAKS0005.sl2` over a backed-up `DRAKS0005.sl2` and start DSR with Steam offline. Expect:
   - 6 characters on the load menu;
   - Continue loads **MWP** in slot 6: Warrior, SL 14, 100 souls, in the Undead Asylum cell (HAVAL's world);
   - Battle Axe and Tiny Being's Ring equipped;
   - the other 5 characters unchanged.
2. **DS2**, with Echoes of Lordran. Copy `games/DS2SOFS0000.sl2`. Expect:
   - **MWP** in slot 5 on the load screen: SL 21, 0:00:00 played;
   - Continue loads MWP in Things Betwixt with test's Sorcerer look;
   - Battle Axe and Silver Eagle Kite Shield equipped;
   - rest at a bonfire once (five placeholder durabilities).
   - The most doubtful step: whether a never-created slot shows at all (provision-ds2.md 3.4).
3. **DS3.** Nothing to copy: the origin is unchanged.

## 6. Call site (Godot `src/DSCollection.Launcher`, not built here; for the inventory/UI thread)

These lines replace the `_Ready` lines of one-character.md section 9 and offline-guard.md 5a, b and d. They were written
against the current `LauncherRoot.cs` but not compiled here (inferred). Names: `LauncherWiring`, `OneCharacterService`,
`CharacterStore`, `SteamOnlineState`, all in Launcher.Model.

`LauncherRoot.cs`:

- Add `using DSCollection.Launcher.Model.OneCharacter;`.
- Add the field `LauncherWiring _wiring = null!;`.
- Replace lines 113-115 (`_launcher.StarterOverride = ...`) with:

```csharp
        _wiring = LauncherWiring.Install(_launcher, new OneCharacterService(new CharacterStore()),
            steam: () => SteamOnlineState.Probe(_settings.SteamRoot),
            offServer: LauncherWiring.OffServerStarterFrom(multiplayer.Hub.ModeFor, multiplayer.Hub.PrepareLaunchAsync));
```

- In the Booter block (lines 122-134), replace `_launcher.Booter = async (game, start, ct) => { ... }` with:

```csharp
            _wiring.UseBooter(_launcher, async (game, start, boot, ct) =>
            {
                if (!OperatingSystem.IsWindows()) return "Boot: skipped (Windows only)";
                if (!_ui.AutoBoot) { start(); return "Started normally (skip-title boot is off in Settings)."; }
                var result = await booter.BootAsync(game, start, boot, ct);
                return $"Boot: {result.Outcome} ({result.Detail})";
            });
```

- In `TravelAsync`, after `_curtain.Finish(outcome);`, add the one-time question and the read-back:

```csharp
            if (!outcome.Started && _wiring.SaveWrite.LastReport?.ProvisionQuestion is { } q)
            {
                if (q.Ask == DSCollection.Core.Games.ProvisionAsk.ConfirmTemplate)
                    _home.AskYesNo(q.Text, yes: () =>
                    {
                        var (ok, msg) = _wiring.OneCharacter.ConfirmTemplate(game);
                        _home.ShowMessage(msg);
                        if (ok) _ = TravelAsync(game);                 // the launch again, now with the template
                    });
                else _home.ShowMessage(q.Text);                        // free a slot, start the game once, ...
            }
            if (outcome.Started)
                _ = PostExit.RunAfterExitAsync(request, outcome, [_wiring.ReadBack], launchedUtc) /* as in one-character.md 9 */;
```

- Use `_wiring.OneCharacter` wherever one-character.md section 9 says `_oneChar` (`Status`, `Candidates`, `Create`). Its
  travel gating, home page, settings and inventory notes still apply.
- `HomePage.AskYesNo(string, Action yes)` is new (a dialog with Yes/No).

Other start paths:

- **Inventory.** `InventoryScreen.LaunchAsync` must use the same `_launcher`; it does, through `Initialize(_settings,
  _launcher)`.
- **`dsc boot`.** It starts the game with no guard. It is still open (offline-guard.md 5f).

## 7. Open items

Collected from the four verifications and this run. **Decisions for Michael are marked.**

**Online rule**

- **Starts outside the launcher are not guarded** (inferred, guard verify). The Steam library and `dsc boot` start the
  game without the guard. The DSR and DS2 copies sit in the game folders after a sync, so a Steam-library start with Steam
  online would take MWP online. **Decision:** put the player's own save back after the read-back, or a clear UI rule.
- **A fresh launcher folder is unguarded** (inferred). On a new PC, or after `%LOCALAPPDATA%\DSCollection` is deleted, a
  normal online DS3 start of a launcher-written slot is allowed. **Decision:** a marker in the save, or "DS3 offline until
  a character is created".
- **Steam signals need Michael's PC** (unknown, offline-guard.md 6 items 1 and 6):
  - `ActiveUser` in offline mode;
  - whether `WantsOfflineMode` can stay 1 while Steam is online.
- **The ds3os admission and the Seamless session are prepared before the save write** (behaviour change vs HEAD; inferred
  harmless).

**Provisioning**

- **No game has loaded a provisioned slot.** These are in-game check 1 for each game (`scratch/round4-ingame/README.md`).
  The DS2 load screen is the most doubtful (unknown).
- **A fresh install with no fresh character asks `CreateFreshCharacter`** (inferred). Michael today has HAVAL and "test"
  (observed). On a new PC, or once those are played, the launcher would ask him to create a throwaway DSR/DS2 character,
  which his decision rules out. **Decision:** bundle a template (it holds his save data, README honesty rules) or accept
  the one-time step.
- **Templates on another PC.** The templates are copies of Michael's own slots (face, name), stored in
  `%LOCALAPPDATA%\DSCollection\templates\`. They must never be committed. `scratch/round4-ingame/appdata/templates/` is
  gitignored scratch.
- **A deleted DS2 character's slot counts as never created** (observed / source, provision verify). Its leftover entries
  are overwritten by the next provision.
- **DSR slot 7-10 provision side effect** (observed). Every later `MakeLastPlayed` on that file is refused until the
  game saves. It fails safe. The launcher records `Refused` and writes without it.
- **A DS2 or DS3 `MakeLastPlayed` that the writer refuses fails the whole new-slot write in `NewSlotWriter`** (inferred).
  In the launcher path, `SaveWriteStep` retries without it.
- **The DS2 copy assumes Echoes of Lordran.** The "test" world has bonfire 40250, and the Standard Bolt is the 66M row
  (observed). The launcher has no "no mods" switch for DS2 (only DS3 `DS30000.sl2` is treated as vanilla).

**One-character flow**

- **Seamless Co-op and the private server play other files** (`.co2`/`.dscol`, `.ds3os`), not the linked `.sl2`. A
  per-mode link is needed. **Decision:** one file per game or both.
- **No cross-process lock** between `dsc character` and the launcher (inferred). Run `dsc character` only with the
  launcher closed.
- **Orphan copies after a replace** need a slot delete in Core.
- **No DS3 restore of the origin.**
- **After DS3 exits, the new DS3 slot is not adopted as the master automatically.** Michael picks it once (`Create`).
- **DS3 Seamless goods 589000-589005** still block DS3 writes after a Seamless session (provision-ds3.md E9; writer and
  catalog owners).
- **Two guards overlap** (`OfflineGuardStep`, and `OnlineGuardStep` fed from it). They are never more permissive than
  the first. Merging them into one step is a clean-up.

**Items (migration.md)**

- **DSR ammo `max_num` 99 in the standard** vs 999 in DSRSave. Plato holds 108 / 118 arrows (observed). This is for the
  standard's owner.
- **`dsc write` wording for upgrade `Displaced` records.** **`dsc import`/`write` exit 3** on a DSR file with an
  unreadable slot (a `dsc` decision).
- **Display names** are the standard's ("Life Ring" for DS2 40010000, for example).
- **Native stacks above the hold cap** are not cut (inferred). DS2 caps at max(99, existing).

**Godot**

- The call site in section 6 and the Yes/No dialog are not built and not compiled (`src/DSCollection.Launcher` cannot be
  built here).

## 8. Reproduce

```bash
dotnet build DSCollection.slnx --no-incremental                  # 0 errors
dotnet test DSCollection.slnx                                    # 235 + 128; rewrites scratch/migrations and scratch/round4/scenario
dotnet test tests/DSCollection.Launcher.Model.Tests --filter Round4   # the loop alone (about 5 s)
scratch/round4-ingame/make.sh                                    # the in-game files
bash scratch/round3/run-dsc.sh                                   # the 17 dsc commands
sha256sum data/saves/*.sl2                                       # 87828fcd 48b28c5c 8a8ad45d 0eb0694d
```

Disk: an unpruned test run writes about 850 MB under `scratch/migrations`. At the start of this run the shared disk had
1.3 GB free. Deleting only the `bin`/`obj` build folders of the earlier threads' `/tmp/work-*` copies freed 6 GB; their
sources and outputs are untouched.

## Sources

- **Threads' docs:**
  - [`research/provision.md`](research/provision.md) (sections 2, 6 and 10);
  - [`research/one-character.md`](research/one-character.md) (sections 4, 7, 9 and 12);
  - [`research/offline-guard.md`](research/offline-guard.md) (sections 2, 5 and 6);
  - [`migration.md`](migration.md);
  - [`round3-results.md`](round3-results.md).
- **Verify reports** of the four threads, as given to this integration run: the provision, onechar, guard and items
  verdicts.
- **Code read, not changed:**
  - `src/DSCollection.Launcher/UI/LauncherRoot.cs` (lines 113-135, the current `StarterOverride` and `Booter`);
  - `src/DSCollection.Core/Online/MultiplayerHub.cs` (`ModeFor`, `PrepareLaunchAsync`);
  - `src/DSCollection.Core/Launch/AutoBootSettings.cs` and `GameBooter.cs`.
