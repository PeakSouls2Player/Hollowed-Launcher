# Mod mount: the DSR files, the launch wiring and the packaged-app folder

Date: 2026-10-30. Research only. No code was changed, and nothing on the PC was written. Scope:

1. The DSR source that a Collection launch mounts, and which DSR patch copy is the latest build.
2. Where mount, unmount and start-up recovery hook into the launch flow, and what changes for `ProfileSwitch`.
3. An audit of the `DSCollection` folder that the packaged Claude app's tool runs wrote, with a migration rule.

The DS2 and DS3 halves are in [`mod-mount-ds2.md`](mod-mount-ds2.md) and [`mod-mount-ds3.md`](mod-mount-ds3.md).

Labels:

- **observed**: read in a file on `player-pc` through `device_bash` (read-only), or decoded here;
- **inferred**: follows from code or from files, but was not seen happen;
- **unknown**.

The Steam game folders cannot be read from here. Anything about what is in them *now* is inferred.

Decoding: the GameParam and item.msgbnd comparisons below were made here with the repo's vendored SoulsFormats and
Smithbox's DS1R paramdefs. The tool is a throwaway in `/tmp/work-dsrwiring/cmp`.

## Summary

- **The latest combined DSR build is `C:\Modding\GearPort\out\dsr`** (observed, all three files written 2026-10-30):
  - `GameParam` `d8d36bbd…`, 05:33;
  - `item.msgbnd` `0d345219…`, 05:24;
  - the two `chr` anibnds, 05:33.

  Its GameParam is the item-standard GameParam (the spells and item-standard patches) **plus added rows only**: no
  existing row was changed. The other copies are older subsets (table in 1.3).
- **What the mount places:** 2178 game files from `out\dsr`.
  - **4 replace stock files**, so they must be parked:
    - `param\GameParam\GameParam.parambnd.dcx`;
    - `msg\ENGLISH\item.msgbnd.dcx`;
    - `chr\c0000.anibnd.dcx`;
    - `chr\c0000_dlc.anibnd.dcx`.
  - **2174 are new:** `parts\*_3000-3733*.partsbnd.dcx`, 2.8 GB.
  - **1140 files are not game files and must not be mounted:** 14 `*.tsv` reports at the top of the folder, and
    `movesets\`, which holds `report.txt`, `cache\` and `EquipParamWeapon.before.param`. So the mount uses an allowlist of
    folders, not "everything under the source".
- **Mount from the producer's own output folder. Make no copy.** `LauncherSettings` gets a per-game `ModSources` map:
  - DSR: `C:\Modding\GearPort\out\dsr`;
  - DS2: `C:\Modding\EchoesOfLordran\game-folder-files\DS2-Game`;
  - DS3: `C:\Modding\BonfireCollection\data\ds3-build`.

  `C:\Modding\DSCollection\mods\dsr` must not be used. It is in the repo, it holds a spells-only GameParam (`e2292ae9…`)
  and nothing else, and it is stale.
- **The first DSR run must bring the install back to stock.** The install's GameParam and item.msgbnd are patched in
  place. Their stock files are `*.before-spells`; `*.before-items` is the spells-only state. Section 1.5 has the
  procedure.
- **New finding (inferred, important):** GearPort's `all-dsr` reads its base GameParam and item.msgbnd **from the Steam
  DSR folder**. Today's `out\dsr` therefore carries the item-standard changes only because the install was patched in
  place when GearPort ran. Once the install is stock, the next `all-dsr` run silently drops these:
  - the titanite remap;
  - Estus Shard 2700;
  - the ring strengths.

  Message for the GearPort and items owners in 1.6.
- **Wiring:**
  - `PlayModeStep` stays first and unmounts any leftover mount, in both modes, before `ToClassic` / `ToCollection`.
  - A new `ModMountStep` is the **last** pre-launch step, after `DifficultyStep`.
  - Unmount runs after the game exits. It also runs when the launch did not start, and when `PostExit` never saw the game.
  - Recovery runs at launcher start-up, on focus-in, and at the start of `dsc boot`.
  - **The mount journal lives inside the game folder, not in `%LocalAppData%`:** section 3 shows that tool runs see a
    different `%LocalAppData%`.
- **ProfileSwitch:**
  - drop `ClassicFiles.DsrInPlace` (the mount owns those files now, and the resting state is stock);
  - keep `LoaderFiles` as a no-op safety net;
  - one test assertion changes.
- **Packaged-app folder (418 MB, 4968 files):**
  - The caches are worth copying: `wiki\` (136 MB, 4777 Fandom pages), `maps\`, `icons\`, `themes\`, `hubs\`.
  - Most of the rest is test state and must not be migrated: `character.json`, `sync-ds2.json`, `pending-loadout-*`,
    `journey.json`, `difficulty\ds3.json`, `autoboot\`, `ui.json*`.
  - `sync-ds2.json` and `backups\ds2\…` record that a test run **wrote Michael's real DS2 save** at 03:34. The backup
    is the only copy of that save from before the write, and it must be kept.

## 1. DSR source and patch copies

### 1.1 `C:\Modding\GearPort\out\dsr` (observed, `ls`/`find`/`du` 2026-10-30)

3318 files, 2.9 GB.

| Path (relative to `out\dsr`) | Files | Size | Mount? | Stock DSR has it? |
|---|---|---|---|---|
| `param\GameParam\GameParam.parambnd.dcx` | 1 | 692,727 (05:33) | yes, **park stock** | yes |
| `msg\ENGLISH\item.msgbnd.dcx` | 1 | 1,369,802 (05:24) | yes, **park stock** | yes |
| `chr\c0000.anibnd.dcx` | 1 | 2,008,377 (05:33) | yes, **park stock** | yes |
| `chr\c0000_dlc.anibnd.dcx` | 1 | 11,813,520 (05:33) | yes, **park stock** | yes |
| `parts\{WP_A,HD,BD,AM,LG}_*_3000-3733[_M].partsbnd.dcx` | 2174 | 2.8 GB | yes, new | no (see below) |
| `*.tsv` (armor, weapons, spells, shops, ds2-*, rig-frames, weapon-ratios) | 14 | 220 KB | **no** | no |
| `movesets\` (`report.txt`, `movesets.tsv`, `categories.tsv`, `EquipParamWeapon.before.param`, `cache\`) | 1126 | 22 MB | **no** | no |

Parts by prefix:

| Prefix | WP_A | AM_A | AM_F | AM_M | BD_A | BD_F | BD_M | HD_A | HD_F | HD_M | LG_A | LG_F | LG_M |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| Files | 384 | 112 | 152 | 158 | 96 | 192 | 196 | 154 | 144 | 164 | 104 | 158 | 160 |

- 895 of the 2174 are `_M` copies.
- The model ids run from 3000 to 3733.

**Why the parts are new (inferred from GearPort's own survey of the install):**

- `GearPort\src\DsrWeapons.cs:13`: "vanilla DSR weapons … models at 2026". The ports use `WP_A_(3000+k)`.
- `DsrArmor.cs:13-14`: "the 3xxx range holds only 3320-3322 and 3460, skipped".
- None of 3320-3322 and 3460 is in `out\dsr\parts` (observed).

The mount still checks every target path and parks anything it finds there. It never assumes a target is free.

**The stock files (inferred, from what GearPort read):**

- The `chr` files: `movesets\report.txt` says `inputs: …\mnt\DARK SOULS REMASTERED\chr\c0000.anibnd.dcx (116 TAEs),
  2141 clips in 14 anibnds`.
- The install's files are read by `CharacterAssets` (`param\GameParam\…`, `paramdef\paramdef.paramdefbnd.dcx`) and by
  `CodexData` (`msg\ENGLISH\item.msgbnd.dcx`).
- DSR ships loose files: `chr\`, `msg\<LANG>\`, `param\{GameParam,DrawParam}\`, `paramdef\`, `parts\`, `map\` and the
  rest, with the exe at the root. So `ExeDirOf(Dsr)` is the install folder (`GameInfo.ExeRelative`).

**Are the `chr` files in the install stock now?** Inferred yes:

- `install-dsr.cmd` keeps its originals in `out\dsr-backup\`, and that folder does not exist (observed).
- The moveset porter refuses an input whose TAEs are already in its free categories (`DsrMovesetPorter.cs`, `DsrInputs.Open`).
  It ran on the install's file at 05:33.
- `install-dsr.cmd` is retired. It now only prints "the DSCollection launcher mounts C:\Modding\GearPort\out\dsr …"
  (observed).

### 1.2 Every DSR patch copy found (observed, SHA-256 prefixes)

| File | SHA-256 | Size | Time | What it is |
|---|---|---|---|---|
| PC `GearPort\out\dsr\param\GameParam\GameParam.parambnd.dcx` | `d8d36bbdd2cc42ef` | 692,727 | 10-30 05:33 | **latest combined** |
| PC `GearPort\out\dsr\msg\ENGLISH\item.msgbnd.dcx` | `0d345219653ffdcf` | 1,369,802 | 10-30 05:24 | **latest combined** |
| PC `GearPort\_old\dlc\dsr\GameParam.parambnd.dcx` | `f7ed609efd762b8d` | 689,646 | 05:22 | older GearPort build (10 fewer goods rows, 10 fewer Magic rows, 20 fewer attacks, 30 fewer bullets) |
| PC `GearPort\_old\dlc\dsr\item.msgbnd.dcx` | `c3a9322bbbe35094` | 1,358,516 | 05:22 | older |
| PC `GearPort\_old\behaviour2\out-dsr\param\GameParam\GameParam.parambnd.dcx` | `e7c252730298f579` | 686,504 | 04:53 | older |
| PC `GearPort\_old\behaviour2\out-dsr\msg\ENGLISH\item.msgbnd.dcx` | `c3a9322bbbe35094` | 1,358,516 | 04:53 | older (same as `_old\dlc`) |
| `/mnt/project-files/items/dsr-patch/GameParam.parambnd.dcx` | `07ecc175e54961bf` | 498,452 | 00:50 | item-standard patch output = spells + items, **inferred to be the file in the install now** |
| `/mnt/project-files/items/dsr-patch/item.msgbnd.dcx` | `dd967435012166fd` | 346,647 | 00:50 | item-standard text ("Estus Shard"), inferred in the install now |
| `/mnt/project-files/spells/dsr/param/GameParam/GameParam.parambnd.dcx` | `e2292ae923a500e2` | 498,505 | 00:33 | spells thread, spells only; **inferred = `*.before-items` in the install** |
| PC `C:\Modding\DSCollection\mods\dsr\param\GameParam\GameParam.parambnd.dcx` | `e2292ae923a500e2` | 498,505 | 00:33 | the same spells-only file, in the repo (stale) |

There is no stock copy anywhere I can read. The stock files are the install's `*.before-spells` files, per
`ClassicFiles.DsrInPlace` and [`classic-mode.md`](classic-mode.md). Their hashes are **unknown** here.

### 1.3 What each GameParam contains (observed, decoded per param)

| Param | spells (`e2292ae9`) | items (`07ecc175`) | GearPort out (`d8d36bbd`) |
|---|---|---|---|
| `EquipMtrlSetParam` (titanite remap) | 51 coloured-titanite slots (stock) | remapped (0 left) | = items |
| `EquipParamGoods` | 272 rows, no 2700 | 273, Estus Shard 2700 | 380 (items + 107 new, 0 changed) |
| `SpEffectParam` rings 2000/2250/2101 | 1.5 / 1.2 / 1.2 (stock) | 1.15 / 1.03, 1.05, 1.09 / 1.1 | = items |
| `Magic` | 141, `6BBA4BA4A0` | 141, `6BBA4BA4A0` (= spells) | 248 (items + 107 new, 0 changed) |
| `EquipParamWeapon` | 1245 | 1245 | 3843 (+2598 new, 0 changed) |
| `EquipParamProtector` | 324 | 324 | 848 (+524 new, 0 changed) |
| `ShopLineupParam`, `Bullet`, `AtkParam_Pc` | 392, 632, 1397 | same | 612, 706, 1446 (all only added) |
| the other 34 params | | identical in all three | |

What this shows:

- Spells to items: only the three item-standard params differ. So the items file is the spells file plus the item
  standard.
- Items to GearPort: no row of the items file was changed or removed. GearPort only added rows. So GearPort's output was
  built on top of the patched install file (inferred: the only way its Mtrl and SpEffect tables can be byte-equal to the
  items file's).
- **`out\dsr` holds spells + item standard + every ported weapon, armour piece and spell.** It is the latest combined
  build.

**item.msgbnd** (`dd967435` to `0d345219`): every entry of the items text is still in GearPort's file (`onlyA=0` in all
20 FMGs), "Estus Shard" 2700 included. GearPort adds about 49,000 entries, and it also **changes 150 existing ones**
(observed). The changes:

- 122 `Weapon_name` lines, `9000000-9000xxx` "Effigy Shield+N" to "Scimitar+N". These are 9M NPC rows, whose params are
  unchanged.
- 24 weapon descriptions.
- 1 `Item_long_desc` (4320).
- **3 `NPC_name` lines:**
  - 5270 "Dragon Slayer Ornstein" to "Dark Sun Gwyndolin";
  - 5370 "Gwyn, Lord of Cinder" to "Dark Sun Gwyndolin";
  - 5390 "Four Kings" to "Bed of Chaos".

If those NPC ids are the ones the game shows on the boss bars, the boss names would be wrong in game (inferred, not
checked). This is for the GearPort owner (1.6).

### 1.4 Where the launcher takes the Collection files from

Recommendation: **mount straight from the folder the producing tool writes**, with a setting per game. Make no copy.

```csharp
// LauncherSettings
public Dictionary<Game, string>? ModSources { get; set; }   // empty = defaults below
public static readonly IReadOnlyDictionary<Game, string> DefaultModSources = new Dictionary<Game, string>
{
    [Game.Dsr] = @"C:\Modding\GearPort\out\dsr",                            // laid out like the install folder
    [Game.Ds2] = @"C:\Modding\EchoesOfLordran\game-folder-files\DS2-Game",  // laid out like Game\ (mod-mount-ds2.md)
    [Game.Ds3] = @"C:\Modding\BonfireCollection\data\ds3-build",            // the me3 package path (mod-mount-ds3.md)
};
```

Core's `ModSources.SourceOf(game, rel)` resolves through the per-game **manifest**, the allowlist. For DSR the manifest is:

- `param\GameParam\GameParam.parambnd.dcx`;
- `msg\ENGLISH\item.msgbnd.dcx`;
- `chr\c0000.anibnd.dcx`;
- `chr\c0000_dlc.anibnd.dcx`;
- `parts\*.partsbnd.dcx`.

The difficulty thread's `DifficultyStep` uses `SourceOf` for its GameParam and item.msgbnd. The UI readers below use it too.

Why not a launcher-owned copy:

- **`C:\Modding\DSCollection\mods\dsr`** is the repo, where the lead is the single writer. A 2.9 GB tree there would
  show up in git. Today it holds only the stale spells-only file.
- **A `C:\Modding\DSCollection-mods` copy** would be a second 2.9 GB that goes stale at every GearPort run. That is the
  same failure as Bonfire's stale `package\bonfire`.
- **Hard-link snapshots would not freeze a build.** GearPort writes with `File.WriteAllBytes` and `BND3.Write(path)`.
  Inferred: those truncate in place, so the content changes under every link to the file.
- **A copy would not help the difficulty writer either.** It now overwrites in place too (difficulty handoff patch
  `6ed45d7`).

Two guards make the live folder safe to mount (inferred, both cheap):

1. **Refuse to mount while GearPort is building.**
   - Check for a `dotnet` process whose command line names `GearPort.dll`.
   - Or have GearPort write an `out\dsr\.building` marker and remove it at the end.
   - A half-written `out\dsr` would otherwise be mounted.
2. **Check the build is consistent before mounting.** Every `equipModelId` 3000-3999 in the source GameParam's
   `EquipParamWeapon` and `EquipParamProtector` must have its `parts\` file. A part the param names but that is missing
   gives an invisible model or a crash.

UI readers that read DSR's install today will see **stock** files once the resting state is vanilla. Each should take
`ModSources.SourceOf` first and fall back to the install (Godot, not built here):

- `UI/Render/CharacterAssets.cs:63-70`: the `GameParam` handed to `DsrModelTable`;
- `UI/Codex/CodexData.cs:53`: `DsrText`;
- `Core/Difficulty/AreaScaling.cs:71` (`DifficultyFiles.ForInstall`): DSR needs the source GameParam and msg. DS3 needs
  `ds3-build\Data0.bdt` and `msg\engus\item_dlc2.msgbnd.dcx`. With me3 there is no `modengine.ini`, so DS3 difficulty
  silently edits nothing today. This is the difficulty thread's change.

### 1.5 First run: bring the DSR install to stock (proposed `ModMount.EnsureBaseline(Dsr)`)

The install now holds the following (inferred from the patch chain and `ClassicFiles` comment):

| Path | What it is |
|---|---|
| `param\GameParam\GameParam.parambnd.dcx` | spells + items, expected `07ecc175…` |
| `….before-items` | spells only, expected `e2292ae9…` |
| `….before-spells` | stock |
| `msg\ENGLISH\item.msgbnd.dcx` | patched, expected `dd967435…` |
| `msg\ENGLISH\item.msgbnd.dcx.before-*` | the same pattern as GameParam |

The procedure runs once per install, before the first DSR mount and before any Classic DSR launch:

1. **Refuse while DSR runs.** Do the same while a mount journal is open, and recover that journal first.
2. **Find each file's stock copy.** For each of the two patched files, stock = the first of `.before-spells`,
   `.before-items` that exists. This is `ClassicFiles.DsrInPlace`'s order. Log, and do not refuse, when the hashes are
   not the expected ones above: a difficulty run or a hand patch may have changed them.
   - Sanity-decode the stock candidate. It must have `Magic` with 141 rows, no goods 2700, and Havel `SpEffect` 2000
     `equipWeightChangeRate` 1.5.
   - If it looks patched, refuse, and say "Verify integrity of game files in Steam, then start again".
3. **If live == stock, it is already stock.** Record it and stop.
4. **Back up first.** Copy the live (patched) file into `<install>\_dsc-mount\first-run\<yyyyMMdd-HHmmss>\<rel>`, check
   its SHA-256, and only then copy the stock file over live (temp file, replace, re-hash).
   - Copies, never moves: the `.before-*` files stay where they are, for the Classic thread's existing tests and for
     Michael.
   - Write `<install>\_dsc-mount\baseline.json` with these fields: `rel`, `stockSha`, `stockFrom`, `wasSha`, `backup`.
5. **Record the other targets.** Also record `chr\c0000.anibnd.dcx` and `chr\c0000_dlc.anibnd.dcx` as stock with their
   current hash. They have no backups; 1.1 says they are inferred stock.
   - From here on, a later mount refuses if a parked stock file no longer has the baseline hash.
   - An optional stronger check: Steam's depot manifest for depot 570941 in `Steam\depotcache\*.manifest` lists a SHA-1
     per file (inferred; whether a current manifest is cached is unknown).

No delete happens anywhere. The worst case is one extra 692 KB plus 347 KB backup in the install.

### 1.6 Message for the GearPort and items owners

> GearPort `all-dsr` reads its base `GameParam.parambnd.dcx` / `item.msgbnd.dcx` from `--dsr` (default: the Steam DSR
> folder). Today's `out\dsr` contains the item-standard changes (EquipMtrlSetParam remap, Estus Shard 2700, ring
> SpEffects 2000/2250/2101; observed byte-equal to `items/dsr-patch`) only because the install held the patched file
> when GearPort ran. The install becomes stock under the mount design, so the next `all-dsr` will drop them. Either:
> 1. make the item-standard patch (`items/dsr-patch/src`) a GearPort step that runs on `out\dsr` after `all-dsr`; or
> 2. pass `--dsr-param`/`--dsr-msg` pointing at a kept combined base (spells + items) outside the install.
>
> GearPort must also stop reading the base from the install while a Collection session is mounted: the install then
> holds links to `out\dsr` itself.
>
> Also: `out\dsr\msg\ENGLISH\item.msgbnd.dcx` changes 150 existing entries. Check NPC_name 5270/5370/5390 ("Dragon Slayer
> Ornstein", "Gwyn, Lord of Cinder", "Four Kings" → "Dark Sun Gwyndolin" ×2, "Bed of Chaos"), and the 9000000 "Effigy
> Shield" names → "Scimitar".

### 1.7 DSR mount specifics (proposed, for the Core `ModMount`)

**Links:**

- Use `CreateHardLinkW` (kernel32, no admin).
- `ERROR_NOT_SAME_DEVICE` (17) means another volume. Fall back to copy with a warning, and record a SHA-256 instead of an
  identity.
- C:\Modding and the Steam library are both on C: (inferred from the paths; the volume serials are unknown).

**Identity:**

- Record `(VolumeSerialNumber, FileIndexHigh:Low)` from `GetFileInformationByHandle` at mount time.
- At unmount, the game-folder path must still have **that** identity, whatever the source has now.
- A GearPort rebuild that replaced a source file (new file index) leaves the old link ours, and removing it is correct.
- A file with any other identity is foreign: leave it in place and report it.
- .NET has no hard-link or file-id API, so P/Invoke is needed. Linux tests: `link()` / `stat()` via libc, or an
  `IFileIdentity` fake.

**Parking:**

- `File.Move(live, <install>\_dsc-mount\parked\<rel>)`: same volume, atomic, with the hash taken first. This covers the
  4 stock files, about 16 MB.
- Unmount: remove the link, move the parked file back, re-hash.
- If something else is at the live path by then, for example a Steam verify put a stock file there: keep both, change
  nothing, and report.

**Journal:**

- `<install>\_dsc-mount\journal.json` is written **before** the first link, with the whole plan and phase `Mounting`.
- Recovery walks every entry:
  - absent: skip;
  - our identity: unlink;
  - parked file present: move it back.
- 2178 links take about 2 s (inferred, not timed).

**Hazards** (inferred):

- Any program that writes *in place* to a mounted path in the install during a session writes into GearPort's source.
  Examples: Smithbox on the game folder, an old patch tool.
- Steam verify or update during a session: Steam's write method is unknown. The window is the play session only.
- Whether Steam's `common` folder is writable without elevation is **unknown**. Earlier mod installs (`lordran.ini`)
  were made there, but nothing shows whether that ran elevated.

## 2. Launch flow and the hooks

### 2.1 How a launch runs today (observed, code read)

**`LauncherRoot._Ready`** (`src/DSCollection.Launcher/UI/LauncherRoot.cs`):

| Lines | What happens |
|---|---|
| 78-79 | `_profiles = new ProfileSwitch()`, then `_profiles.Recover(all)` |
| 80-89 | Steps, in order: `PlayModeStep` (both modes), `PendingLoadoutStep`, `SaveWriteStep(_characters)`, `JourneyBaselineStep` |
| 201-203 | (after the pages) `DifficultyStep` |
| 207-208 | `StarterOverride` = the Multiplayer hub's start |
| 218 | `Booter` = `GameBooter.BootAsync(game, start, BootSettingsFor(game))` |

The round-4 `LauncherWiring.Install` (guard, online guard) is **not applied** in `LauncherRoot` yet
([`round4-results.md`](../round4-results.md), section 6). When it is, it appends its steps after the ones already
registered.

**`GameLauncher.LaunchAsync`** (`Launcher.Model/Launch/GameLauncher.cs`):

1. Runs the steps whose `RunsIn(mode)` is true, in order. The first `Abort` returns `Started=false`.
2. Picks the starter: Classic gets `SteamStarter`, Collection gets `StarterOverride` or `SettingsStarter`. A throw there
   returns `Started=false`.
3. Starts:
   - With a `Booter` (Collection only): `Booter(game, () => starter.Start(game))`. It returns `Started=true` with
     `Process=null`.
   - Without one: `Started=true` with the process.
   - A start exception gives `Started=false`.

**`TravelAsync`** (`LauncherRoot.cs:419-447`):

- `outcome = await _launcher.LaunchAsync(request)`.
- If started: `PostExit.RunAfterExitAsync(request, outcome, Classic ? [SwitchBackStep] : [_readBack], launchedUtc)`.
- **`PostExit`** (`ReadBackStep.cs:134-170`) finds the game by name when `Process` is null, with a 3-minute timeout,
  and waits for it to exit. **If the game is never seen, it returns without running any step.**
- **`_Notification(FocusIn)`** (`LauncherRoot.cs:496-504`) runs `_profiles.Recover(all)` again.

**`dsc boot`** (`src/dsc/BootCommand.cs`): it parses the options, then `GameBooter.BootAsync(game, starter, settings)`.
There is no guard, no ProfileSwitch and no mount. It waits for the exit only with `--overlay`.

**`ProfileSwitch` / `ClassicFiles`** (`Launch/Classic/`):

- The "Collection side" is assumed to be the resting state of the game folder.
- A Classic launch parks these and puts the Classic copies in place:
  - `dinput8.dll` and `modengine.ini` (exe folder; Classic seed `Absent`);
  - DSR's GameParam and item.msgbnd (seed `FromFile` from `.before-spells`, then `.before-items`);
  - the game's save, when it is the Collection's save.
- `SwitchBackStep` and `Recover` put them back.

### 2.2 Where the mount hooks in (proposed)

New Core type `ModMount` (Core/Launch or Core/Mods). It owns:

- `Plan(game)` and `Mount(game)`;
- `Unmount(game)`, which refuses while the game runs;
- `Recover(games)`;
- `EnsureBaseline(game)`;
- `SourceOf(game, rel)`.

The journal and the parked files live in `<install>\_dsc-mount\` (section 3 says why not `%LocalAppData%`). The Model
gets two small classes, `ModMountStep : IPreLaunchStep` and `UnmountStep : IPostExitStep`.

| Hook | Where | What |
|---|---|---|
| **Start-up recovery** | `LauncherRoot._Ready`, right **before** `_profiles.Recover` (line 79) | `_mounts = new ModMount(_settings…)`; `foreach (var l in _mounts.Recover(all)) GD.Print($"Mods: {l}")`. A game still running is skipped ("unmounts after it exits") |
| **Focus-in recovery** | `_Notification`, the same `Task.Run` as `_profiles.Recover` (line 502) | `_mounts.Recover(all)` first, then `_profiles.Recover(all)` |
| **Leftover check, both modes** | `PlayModeStep.RunAsync` (stays the first step) | `mounts.Recover([game])`, then `EnsureBaseline(game)`, then `ToClassic` / `ToCollection`. A refusal aborts. Constructor: `PlayModeStep(profiles, classicEntries, ModMount? mounts = null)` (null keeps today's tests valid) |
| **Mount** | `ModMountStep`, registered **last**: in `LauncherRoot`, right after the `DifficultyStep` registration (line 201-203) | `RunsIn` = Collection only (the interface default). DSR: links + parks. DS2: per `mod-mount-ds2.md` §6. DS3: nothing in the game folder, only refuse a stray `Game\dinput8.dll` / `modengine.ini` (they would load into the me3-started game, and a plain ME 0.1.13 `dinput8.dll` crashed DS3 1.15.2, observed by the spells thread). It is last so that no later step can abort with the mods in place; the difficulty edits (on the sources) are done by then |
| **Unmount after exit** | `TravelAsync`'s Collection post-exit list: `[new UnmountStep(_mounts), _readBack]` | Unmount first, so the folder is vanilla as soon as possible. `PostExit` runs every step even if one fails |
| **Unmount, launch not started** | `TravelAsync`, after `_curtain.Finish(outcome)`: `if (!outcome.Started) _mounts.Unmount(game)` | Covers a `StarterOverride` throw, a start exception, and a booter that failed before it started the game. All happen after `ModMountStep` |
| **Unmount, game never seen** | `TravelAsync`'s `ContinueWith`: `_mounts.Recover([game])` after `PostExit` finishes | `PostExit` skips its steps when the game is not seen within 3 min. `Recover` refuses while the game runs, so it is safe to call always |
| **`dsc boot`** | `BootCommand.Run`, before the booter | `new ModMount(…).Recover([game])`, always (the "every dsc command that launches" rule). New `--collection`: `Mount` before the start; after the start, wait for the exit (as `--overlay` does), then `Unmount`; Ctrl+C waits for the exit and unmounts. Without `--collection` the game boots vanilla. Also add `dsc mount status|recover <game>` for manual repair (reads the journal in the game folder) |
| **Order check** | `_Ready`, after the last `AddStep` | A small Model helper, e.g. `LaunchSteps.Check(_launcher.Steps)`. It throws in debug unless `PlayModeStep` is first and `ModMountStep` is last. A Model test covers the same rule on a `LauncherWiring`-wired launcher |

A launch's step list, Collection DSR, once round-4 wiring is in:

1. `PlayModeStep` (recover, baseline, `ToCollection`);
2. `PendingLoadoutStep`;
3. `OfflineGuardStep`, `OnlineGuardStep`;
4. `SaveWriteStep`;
5. `JourneyBaselineStep`;
6. `DifficultyStep` (edits `SourceOf` files);
7. `ModMountStep`;
8. the start (`Booter` + `GameBooter`).

After the exit:

1. `UnmountStep`;
2. `ReadBackStep`;
3. `Recover([game])`.

**DS3 starter** (for the me3 thread, inferred): me3 is a start program. With the Multiplayer tab on Offline, use
`SettingsStarter` with `LaunchProgram = me3.exe` and `LaunchArguments = launch -p <generated profile>`, or a dedicated
`Me3Starter`. `GameBooter` waits for `DarkSoulsIII.exe` by name, so injection is unchanged.

A Seamless Co-op or ds3os `StarterOverride` replaces that starter, and Bonfire Collection would then not load. The
Multiplayer hub must start through me3 too. That is a decision for that thread.

### 2.3 ProfileSwitch after the change: minimal edit, and a message for the Classic thread

**What changes:** the game folder's resting state is now vanilla. So:

- **DSR entries (`ClassicFiles.DsrInPlace`): drop them.** With a stock resting state, they are no-ops at best
  (live == seed, so nothing moves). At worst they are wrong:
  - If someone cleans up the `.before-*` files, `ToClassic` refuses with "no stock copy" although the live file is stock.
  - If a mount were left over, `ToClassic` would park the Collection's GameParam as "the Collection side" and **put it
    back after Classic**. That would re-install the mod at rest.

  `PlayModeStep` now runs `mounts.Recover` and `EnsureBaseline` before `ToClassic`, and that makes DSR stock for
  Classic.
- **Loader entries (`LoaderFiles`): keep them.** Normally neither side has the file: `liveSha == null && classicSha ==
  null`, so it is skipped (`ProfileSwitch.cs`, the `continue` in the plan loop). If a stray `dinput8.dll` is there (a hand
  install), Classic still starts without it, which is the Classic rule.

  Caveat: `ToCollection` puts the stray file back after Classic. That is accepted, because the mount's DS3 and DS2
  preflight reports it before the next Collection launch.
- **Save entries:** unchanged. Under me3 the Bonfire save is still `BonfireCollection.sl2` (`savefile=` in the profile),
  so `DS30000.sl2` stays Classic's alone.
- **Wording:** "Collection side" becomes "the resting game folder + the Collection's save". Change it in the
  `ProfileSwitch` class comment, the `ClassicFiles` comment, `PlayMode.cs` and `classic-mode.md`'s file table.

**Test impact:**

- `ClassicModeTests.Classic_files_for_each_game` (lines 175-177) asserts the two DSR entries. Replace that with
  `Assert.DoesNotContain(dsr, e => e.Id.StartsWith("game/param") || e.Id.StartsWith("game/msg"))`.
- The `ProfileSwitch` round-trip tests with explicit `FromFile` entries (lines 151-163) stay valid: `ClassicSeed.FromFile`
  itself stays, and `ClassicExtraFiles` can still use it.
- `ClassicRealFilesTests` follows `ClassicFiles.For` and needs no change.

Message for the Classic thread (ready to paste):

> The project lead switched the Collection to "mount for the session": the vanilla game folder is the resting state; a
> Collection launch mounts the mod right before the start and unmounts after exit (journal in `<install>\_dsc-mount\`).
> For Classic this means:
> 1. `PlayModeStep` stays first. It gets an optional `ModMount` and, in **both** modes, calls `mounts.Recover([game])`
>    and `mounts.EnsureBaseline(game)` **before** `ToClassic` / `ToCollection`; a refusal aborts.
> 2. Drop `ClassicFiles.DsrInPlace` and its two entries. DSR is stock at rest now (the first run restores the
>    `.before-spells` files with a backup), and the mount owns those paths. Keep `ClassicSeed.FromFile` for
>    `ClassicExtraFiles`. Update `Classic_files_for_each_game` lines 175-177.
> 3. Keep `LoaderFiles`: normally a no-op, and Classic never starts with a stray loader.
> 4. Keep the save rule unchanged (me3 keeps `savefile="BonfireCollection.sl2"`).
> 5. Rename "Collection side" to "the resting game folder" in comments and `classic-mode.md`.
>
> `SwitchBackStep` / `Recover` need no change: a Classic session never has a mount.

## 3. Audit: `C:\Users\player\AppData\Local\Packages\Claude_pzs8sxrjxfjjc\LocalCache\Local\DSCollection`

Observed with read-only `ls`, `cat` and `sha256sum`: 4968 files, 418 MB. The real `%LocalAppData%\DSCollection`
(`C:\Users\player\AppData\Local\DSCollection`) does not exist (observed).

Programs started from the packaged Claude app have their `%LocalAppData%` writes redirected here. So `dsc` and the
launcher, when tool runs start them, write here. The proof (observed): `sync-ds2.json` names its backup as
`C:\Users\player\AppData\Local\DSCollection\backups\ds2\…`, and the file is in this folder.

**Consequence for the mount:** a journal in `%LocalAppData%` would be invisible across that boundary. A mount made by an
agent's `dsc boot --collection` would never be recovered by the launcher Michael starts himself. So the journal, the
parked files and the baseline live **in the game folder** (`<install>\_dsc-mount\`), which both contexts see.

The same split applies to these, which tool runs and Michael's launcher each keep separately:

- `ProfileSwitch`'s `profiles\`;
- the save-sync records;
- the difficulty ledgers.

### 3.1 Every file, classified

| Path | Size / count | Time (10-30) | What it is | Migrate? |
|---|---|---|---|---|
| `wiki\fandom\` (`pages.jsonl.gz`, `redirects.tsv`, `source.json`, `images\`) | 114 MB | 04:01 | Fandom wiki download: 4777 pages, 2027 redirects, `Complete: true`, CC BY-SA 3.0 | **yes** (cache, slow to rebuild) |
| `wiki\ds2wikigg\` (same layout) | 22 MB | | DS2 wiki.gg download | **yes** |
| `maps\dsr\` 103, `maps\ds2\` 140, `maps\ds3\` 84 (`atlas.json`, floor PNGs) | 63 MB | 03:46 | rendered map cache | yes (cache; rebuildable) |
| `icons\v1\` | 27 PNG, 244 KB | 00:39 | item icon cache (`a19500000.png`...) | yes (cache) |
| `themes\` (`README.txt`, `{dsr,ds2,ds3}\boxart.png`, `common\` empty) | 1.7 MB | 00:35 | theme folder (`ThemeAssets.EnsureFolders`) with fetched box art | yes |
| `hubs\bounds.tsv` | 36 KB | 03:34 | map bounds cache, keyed by absolute path, size and mtime ticks (self-invalidating) | yes (cache) |
| `ds3os\Injector.dll` | 1.3 MB | 00:18 | ds3os injector the Multiplayer hub expects at `%LocalAppData%\DSCollection\ds3os\Injector.dll` (`LauncherRoot.cs:532`) | optional: copy only after checking it against the ds3os release it came from (its origin is unknown here) |
| `launcher.json` | 587 B | 06:05 | `SavePath`s are Michael's real saves; `Slot` DSR 4 (MIKEBTC), DS2 2 (ACHILLES), DS3 2; `ShownGame: Dsr`; `PlayMode: Collection`; `Difficulty: Off`; `SteamRoot` | **filtered:** keep `SteamRoot`, `Games.*.InstallDir/LaunchProgram/LaunchArguments/ClassicExtraFiles` (none set) and path settings; **drop `Games.*.Slot` and `ShownGame`** (test picks; the one-character flow decides) |
| `ui.json` | 301 B | 06:05 | `PlayModeChosen: true`, `World: Ds3`, `AutoBoot: true`, volumes | **no**: set by screenshot runs (see the backups). Michael must see "How will you play?" once. Defaults are right |
| `ui.json.bak-shots`, `-shots2`, `-shots3`, `-shots4` | 301 B each | 04:35-05:49 | screenshot-run backups | no |
| `planner-draft.json` | 180 B | 06:05 | empty "New build" | no (the default) |
| `character.json` | 14 KB | 03:34 | master **ACHILLES** (Michael's own DS2 slot 2 character, SaveDev-edited, `write-ds2.md`), **format v1**, revision 1, linked to DS2 only; written stats 99 ×9, SL 838, 100,000,719 souls. Made by a pre-round-4 UI test | **no**: Michael's decision is one character, made in DS3 (round-4). Migrating would make ACHILLES the launcher's character |
| `sync-ds2.json` | 921 B | 03:34 | save-sync record: **wrote Michael's real `…\Roaming\DarkSoulsII\0110000100bc614e\DS2SOFS0000.sl2`** slot 2: `originalSha256 21cf6105…`, `writtenSha256 50a404a0…`, `readBackPending: true`, `lastPlayed: SetUnconfirmed` | **no**: the next DS2 launch would read slot 2 back into the test master. See 3.2 |
| `backups\ds2\20261030-033423-9046587_DS2SOFS0000.sl2` (+ `.state\reason.txt` "Before launching Dark Souls II…") | 8.25 MB | 03:34 | the real DS2 save **before** that write; SHA-256 `21cf6105…` = `originalSha256` (observed) | **do not migrate as a restore point. Keep it.** Archive it (3.3) |
| `pending-loadout-ds2.json`, `pending-loadout-ds3.json` | ~0.5 KB | 03:34, 02:14 | test loadouts (2010000, 21040000, 19500000-19503000) | **no**: `SaveWriteStep` would apply them at the next launch |
| `journey.json` | 10 KB | 06:05 | journey since 2026-10-29 22:46. Worlds: DS3 "ACHILLES" slot 2 SL 802 (5 sessions = the 01:44-02:03 boot tests), DS2 ACHILLES SL 838, DSR MIKEBTC SL 25. Achievements `sl-150`, `souls-10m`... unlocked at the first read | **no**: contaminated by test characters. The real journey starts at the first real read |
| `difficulty\ds3.json` | 18 KB | 04:57 | DS3 difficulty ledger, **129 entries still "Written"** (96 `SpEffect` 7000-70x0 cells, scaled ×1.14-2.94; 33 place-name lines in `地名*.fmg`). Which file holds these values is **unknown**: the ledger has no path, and `DifficultyFiles.ForInstall(Ds3)` edits `Game\<modOverrideDirectory>\Data0.bdt` only when a `modengine.ini` was in the DS3 folder | **no, but hand it to the difficulty thread first**: it is the only record of the original values. Run `dsc difficulty ds3 off` with this ledger against the file it edited before discarding it |
| `autoboot\dscboot-<hash>.dll` ×16 | ~36 MB | 00:29-06:03 | per-build boot DLL copies (a running game locks its copy) | no (regenerated per launch) |
| `autoboot\dscboot-dump-ds3.bin` | 91 MB | 02:28 | unpacked DS3 image dump (logo-pattern research) | no |
| `autoboot\dscboot.ini` | 555 B | 06:03 | test config: `selftest = 1`, overlay on, `font_dir = C:\Modding\DSCollection\src\…`, `[minimap] probe = 1` | **no**: rewritten before each start, and these test switches must not leak |
| `autoboot\dscboot.log`, `boot-times.tsv` (6 DS3 boots 01:44-02:03, about 20.7 s each), `dscboot-casts.tsv` | 163 KB, 435 B, 4.9 KB | | logs and per-launch tables | no |
| `autoboot\selftest\`, `selftest-prev-014013\`, `selftest-prev-020316\` (12 PNG + `report.txt` each) | ~90 MB | 05:12-06:04 | overlay self-test screenshots (`report.txt`: PASS ×3) | no |

**Absent** (observed). This means no Classic switch, no captured template and no mount was ever made from this context:

- `profiles\`;
- `templates\`;
- `characters\`;
- `difficulty\dsr.json`;
- any `mounts` or `_dsc-mount`.

### 3.2 The real DS2 save was written by a test run (observed; for Michael)

At 03:34 a launcher run from the packaged app wrote ACHILLES into slot 2 of Michael's **real** DS2 save:

- `sync-ds2.json`: `writtenStats` 99 ×9, SL 838;
- `backupPath` holds the original.

The save was played after that: `DS2SOFS0000.sl2` is dated 05:07 and is now `ef7a5e8bb58b8e17…`, which is neither the
original nor the written hash. That fits the in-game tests.

Michael should know that his pre-test DS2 save is `backups\ds2\20261030-033423-9046587_DS2SOFS0000.sl2` in the packaged
folder. Whether he wants it back is his call. The real launcher has no record that slot 2 holds a launcher-written
character, so the offline guard does not protect it (inferred). ACHILLES was SaveDev-edited by Michael before this
(`write-ds2.md`), so his online rule already applies to that character.

### 3.3 Migration rule (proposed)

The rule is one-time, an explicit allowlist, and **copy only, never move**. It runs in the launcher on Windows. A
`dsc appdata import [--dry-run]` command does the same from the command line.

1. **When:** at launcher start-up, only if the real `%LocalAppData%\DSCollection` has no `migrated-from-packaged.json`
   and `%LocalAppData%\Packages\Claude_*\LocalCache\Local\DSCollection` exists. Glob the package folder name: the suffix
   is per install.
2. **Copy, if the real folder lacks it:**
   - `wiki\`, `maps\`, `icons\`, `themes\`, `hubs\`;
   - `ds3os\Injector.dll`, only if its SHA-256 matches a known ds3os release;
   - from `launcher.json`, only the machine settings: `SteamRoot`, and per game `InstallDir`, `LaunchProgram`,
     `LaunchArguments`, `ClassicExtraFiles`, `SavePath`. Plus `Difficulty`, `ModSources`, the data-dir lists and
     `BootDll`. Never `Slot` or `ShownGame`.
3. **Never copy:**
   - `character.json`, `characters\`, `sync-*.json`, `pending-loadout-*.json`, `journey.json`;
   - `backups\`, `templates\`, `profiles\`, `difficulty\`, `autoboot\`;
   - `ui.json*`, `planner-draft.json`, `*.bak*`;
   - anything unknown.

   The rule behind this list: **anything that names a save, a slot, a character or a ledger of written values stays
   behind.** Its meaning depends on which process wrote it.
4. **Archive the evidence:** copy `backups\` into `%LocalAppData%\DSCollection\archive\packaged-app-<date>\`, checked.
   `RestorePoints` must not list it as a restore point. Then show one line: "A pre-test copy of your DS2 save from
   2026-10-30 03:34 is kept in …".
5. **Write `migrated-from-packaged.json`:** each copied file with its SHA-256, and the skipped list with a reason. Never
   delete the source folder. Michael removes it himself if he wants.
6. **Fresh-folder caveat** (round 4, section 7, "A fresh launcher folder is unguarded"): after migration, the real folder
   has no master character and no sync records. Michael creates the one character in DS3 once (`Create`), and the DSR
   and DS2 template questions are asked again (`templates\` was never captured).

## 4. Open / unknown

| # | Item | Status |
|---|---|---|
| 1 | Stock hashes of DSR's `*.before-spells` | unknown (install not readable) |
| 2 | Whether the install's live GameParam / item.msgbnd are `07ecc175` / `dd967435` | inferred |
| 3 | Whether the `chr` files are stock | inferred |
| 4 | Whether Steam's `common` folder is writable without elevation for links and `_dsc-mount\` | unknown |
| 5 | How Steam writes during verify or update (through a hard link?) | unknown; exposure is the session only |
| 6 | Which DS3 file holds the 129 written difficulty values in the packaged `difficulty\ds3.json` | unknown |
| 7 | Whether GearPort's 3 NPC-name changes show on boss bars | inferred risk |
| 8 | Whether a cached Steam depot manifest exists for a SHA-1 stock check | unknown |
| 9 | The Godot call-site edits in 2.2 | not built or compiled here (inferred from `LauncherRoot.cs` as read) |

## Sources

- **PC, read-only:**
  - `C:\Modding\GearPort\out\dsr\**` (`ls`, `find`, `du`, `sha256sum`);
  - `GearPort\src\{DsrWeapons,DsrArmor,Program}.cs`, `MovesetsDsr\DsrMovesetPorter.cs`;
  - `GearPort\install-dsr.cmd`, `gearport.cmd`;
  - `GearPort\_old\{dlc,behaviour2}\…`;
  - `C:\Modding\DSCollection\mods\dsr\`;
  - `out\dsr\movesets\report.txt`;
  - `BonfireCollection\tools\smithbox\Assets\PARAM\DS1R\Defs\{EquipMtrlSetParam,EquipParamGoods}.xml`;
  - the packaged `DSCollection` folder (every file listed in 3.1; JSON read);
  - `C:\Users\player\AppData\Roaming\DarkSoulsII\0110000100bc614e\DS2SOFS0000.sl2` (hash and time only).
- **Project files:**
  - `/mnt/project-files/items/dsr-patch/{GameParam.parambnd.dcx,item.msgbnd.dcx,src/Program.cs}`;
  - `/mnt/project-files/spells/dsr/…`;
  - `/mnt/project-files/difficulty/handoff/0001-Difficulty-writer-overwrite-files-in-place-so-mounte.patch`.
- **Repo code, read:**
  - `Launcher.Model/Launch/{GameLauncher,ReadBackStep,DifficultyStep,PendingLoadoutStep}.cs`;
  - `Launch/Classic/{PlayMode,PlayModeSteps,ProfileSwitch,ClassicFiles}.cs`;
  - `OneCharacter/LauncherWiring.cs`, `LauncherSettings.cs`;
  - `Core/Difficulty/AreaScaling.cs`;
  - `src/DSCollection.Launcher/UI/{LauncherRoot,LauncherRoot.Overlay}.cs`, `UI/Render/CharacterAssets.cs`,
    `UI/Codex/CodexData.cs`;
  - `src/dsc/{BootCommand,DifficultyCommand}.cs`;
  - tests `ClassicModeTests.cs`, `ClassicRealFilesTests.cs`.
- **Docs:**
  - `README.md`, `docs/round4-results.md`;
  - `docs/research/{offline-guard,autoboot,classic-mode,mod-mount-ds2,write-ds2,provision-ds2}.md`.
