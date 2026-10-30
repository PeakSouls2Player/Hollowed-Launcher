# Core saves API (`DSCollection.Core.Saves`)

Date: 2026-10-30. Thread: saveapi. Code: `src/DSCollection.Core/Saves/` (new), `src/dsc/` (refactored to use it),
`tests/DSCollection.Core.Tests/Saves/` (17 tests). Nothing was committed.

Labels: **observed** (seen in a file or a run here), **inferred** (derived, not confirmed), **unknown**.
This container runs Linux, so no Windows-only path was exercised here (see "What was not checked").

## Why

dsc and the launcher each had their own copy of the same save code:

- dsc had game detection (`SaveDetector`), slot enumeration and the starting-class lookup (`ShowReport`).
- `Core/Migration/MigrationSaves` had another copy of the class lookup.
- The launcher's model (`Launcher.Model/Saves/CharacterLoader.cs`, `SaveLocator.cs`) had a third copy, plus its own
  folder search.

That code now lives once, in Core, and dsc calls it.

## The API

| Type (file) | What it does |
|---|---|
| `SaveFiles` (`SaveFiles.cs`) | `Detect(path, forced?)` opens and decrypts a `.sl2` and decides the game by trying each key, the file name's guess first. `TryDetect` does the same without throwing. `GuessFromName(path)`. This is dsc's `SaveDetector`, moved unchanged. |
| `OpenedSave` | The result of `Detect`: `Path`, `Game`, `Detection`, exactly one of `Dsr` / `Ds2` / `Ds3` (the decrypted file), `Problems`, `HowDetected`, `SlotNumbers`. |
| `SaveDetection`, `RejectedKey` | How the game was decided: whether it was forced, the file name's guess, and the keys rejected first. `Describe(forcedBy = "--game")` gives the line dsc prints after `Detected:`. |
| `SaveSlots` | Slot numbering. DSR and DS2 are 1-10, DS3 is 0-9. `MenuPosition` is the 1-based position on the load screen. `IsValid`. |
| `StartingClasses` (`StartingClasses.cs`) | `Of(OpenedSave, slot)` gives a `StartingClassInfo(Name, Id, Source)`. Per game: DSR class byte relative to the anchor, DS2 byte +0x404, DS3 `USER_DATA010` summary byte. `NameOf(game, path, slot)` has the same contract as `MigrationSaves.StartingClass`. `Ds2ClassIds` is the one DS2 id table. |
| `CharacterIndex` (`CharacterIndex.cs`) | `Read(path)` / `Read(OpenedSave)` lists the occupied slots as `CharacterSummary`: slot, menu position, name, SL, class, play time, `Label`, and `Problem`. It decodes no item, equipment, flag or boss. `Summarize(save, slot)` gives one slot. |
| `SaveReaders` (`SaveReaders.cs`) | Full reads through the game readers, with one set of item-name tables. `Slots(save)` gives deferred per-slot reads (what `dsc show` uses). `ReadSlot`. `ReadAll` throws on the first unreadable slot, as `MigrationSaves.Read` does. `ReadEach` gives a `SaveRead` with `Characters` and per-slot `SlotError`s, as `CharacterLoader` does. `IsSlotFailure(ex)`. |
| `SaveLocations` (`SaveLocations.cs`) | Finds and lists save files (it never opens them). `Scan(game, roots?)`, `ScanAll(roots?)`, `Pick(game, configured, scan, includeModSaves = false)`, `Root`, `GameFileName`, `ExpectedPath(game, steamAccountId, roots)`, `AccountFolderName`, `SteamAccountIdFromFolder`. |
| `SaveRoots` | The Documents and roaming AppData folders. `Current()` uses the Known Folder API. `ForProfile(profileDir)` is an inferred guess for another Windows user. |
| `SaveScan`, `FoundSave`, `SaveAccountFolder`, `SaveKind` | The scan result. `Saves` holds the game's own saves (newest first). `ModSaves` holds every other `.sl2` in a save folder, such as `BonfireCollection.sl2`. `CoopSaves` holds `DS30000.co2` / `.dscol`. `Folders` lists every Steam-account folder; `SteamAccountIds` lists their ids, and `Notes` holds anything unusual. |
| `KnownFolders` | `SHGetKnownFolderPath(FOLDERID_Documents / FOLDERID_RoamingAppData)` on Windows. It falls back to `Environment.GetFolderPath`. |
| `GameNames` | `Arg` (dsr/ds2/ds3), `Short` (DSR/DS2/DS3), `Full`, and `Parse` for the command-line spellings (dsr/ds1/ds1r, ds2/ds2s/sotfs, ds3). |

### Where the saves are (what `SaveLocations` assumes)

| Game | Path | Status |
|---|---|---|
| DSR | `<Documents>\NBGI\DARK SOULS REMASTERED\<Steam account id, decimal>\DRAKS0005.sl2` | **observed** on Michael's PC: `C:\Users\player\OneDrive\Documents\NBGI\DARK SOULS REMASTERED\12345678\DRAKS0005.sl2`. Documents is redirected to OneDrive. |
| DS2 SotFS | `%APPDATA%\DarkSoulsII\<16 hex digits>\DS2SOFS0000.sl2` | from the README. The hex folder is **inferred** to be the SteamID64 (`0x0110000100000000 + account id`). |
| DS3 | `%APPDATA%\DarkSoulsIII\<16 hex digits>\DS30000.sl2` | same as DS2 |
| Bonfire Collection | `BonfireCollection.sl2` | **unknown** folder. The scan looks in each DS3 account folder and in `DarkSoulsIII\` itself. |
| Seamless Co-op | `DS30000.co2` (the mod's default; **inferred**) or `DS30000.dscol` (Core.Online `SeamlessCoopSession.SaveExtension`) next to the game's save | listed as `Coop` |

The account id ties the three games together: one Steam user is `12345678` in DSR and `0110000100bc614e` in DS2 and
DS3. `FoundSave.SteamAccountId` gives that number for every file, so the launcher can match the same Steam user's saves
across games. The conversion is tested; whether the DS2/DS3 folders really carry this name on Michael's PC is
**inferred**. The launcher's own test (`LaunchTests.Save_locator_finds_saves_newest_first`) uses the same hex name.

## dsc after the change

- `src/dsc/SaveDetector.cs` was deleted; its logic is now `SaveFiles` / `OpenedSave` / `SaveDetection`.
- **`Program.cs`**: `show` calls `SaveFiles.Detect`, and `--game` parses through `GameNames.Parse`.
  `Program.GameArg/GameLabel/GameName` forward to `GameNames`.
- **`ShowReport.cs`**: slot enumeration is now `SaveReaders.Slots`, and the class lookup is now `StartingClasses.Of`. Its
  DS2 class table is removed; the item-name tables come from `SaveReaders` and are created on first use. The rest is
  unchanged: the report, the stat translation, the equipment names and the boss table.
- **`MigrateCommands.cs`**: `OpenSave` calls `SaveFiles.Detect` and then `SaveReaders.ReadAll` on the file it has
  already decrypted.
  - Before, `MigrationSaves.Read` decrypted the file a second time.
  - The class lookup is `StartingClasses.Of(opened, slot)`. Before, `MigrationSaves.StartingClass` decrypted it a
    third time, and for DSR it also built a reader with fresh name tables.
  - `ParseGame` uses `GameNames.Parse`.
- `WriteVerifier` still uses `MigrationSaves.Read` to re-read the output and the input. That is on purpose: it is
  dsc's independent check, and it opens the files itself.

### Output is byte-identical (observed)

Method: the unchanged tree and the refactored tree were each built in `/tmp`.
`/tmp/saveapi-cmp/run.sh` ran 66 `dsc` commands with each build, on copies of the four saves. Each run recorded stdout,
stderr and the exit code of every command, the SHA-256 of every output file and the SHA-256 of every input.
`/tmp/saveapi-cmp/compare.sh` then compared the two runs.

What the 66 commands cover:

- **`show` on every save:** all four saves, plus three renamed copies that exercise every detection branch:
  `mystery.sl2` (DSR, no hint), `DS2SOFS-fake.sl2` (DS3 named as DS2) and `DS3-looks-like.sl2` (DS2 named as DS3).
  Each one was shown as text, as `--json` and with `--max-items 2 --no-warnings`.
- **`show` options:** `--slot` (occupied and empty), `--game` (right, wrong, `DS1R`, unknown), a file that is not a
  save, a missing file, an unknown option, no file and two files.
- **The other commands:** `dsc` with no arguments, `--help`, an unknown command and `boot`.
- **The writing commands:** every `import` / `write` / `migrate` run of `docs/milestone2-results.md`, the refusals, the
  same-game refusal, a forced wrong game, and `--source-game` / `--game`.

Result:

- **Identical** for all 66 commands: stdout, stderr and exit codes.
- Every written `.sl2` is identical.
- Every launcher `.json` is identical once the `lastSyncUtc` / `lastReadUtc` timestamps are masked.
- The inputs are unchanged.
- The one varying field is the timestamp, which is also why the 16-hex-digit SHA prefix of a `.json` input appears in
  the self-check lines. It varies between two runs of the *same* build, so the compare masks it.

Michael's four saves in `data/saves` were only read: their SHA-256 is checked before and after in
`SaveFilesTests.Detects_each_real_save_and_renamed_copies` and `Index_matches_the_full_read`.

Tests: `dotnet test DSCollection.slnx` gives **174 pass**: 147 Core (130 before + 17 new) and 27 Launcher.Model.

### Cost (observed, one fresh process per run, 3 runs each, JIT included, this container)

| Save | `Detect` | `CharacterIndex.Read(path)` | `Detect` + `SaveReaders.ReadEach` | `CharacterLoader.Load` (launcher today) |
|---|---|---|---|---|
| DRAKS0005.sl2 | 75-83 ms | 75-108 ms | 119-153 ms | 106-157 ms |
| DS2SOFS0000.sl2 | 73-85 ms | 66-82 ms | 104-114 ms | 112-129 ms |
| DS30000.sl2 | 63-79 ms | 97-186 ms | 144-171 ms | 143-153 ms |
| BonfireCollection.sl2 | 67-73 ms | 88-103 ms | 146-150 ms | 130-149 ms |

Decrypting the file is most of the cost of the index. Within one process, once the file is decrypted, the index took
0-9 ms and a full read 2-60 ms (from the test output). The full read is slower mainly the first time, while the
row-name tables load.

## What the inventory thread's `Launcher.Model/Saves` can switch to

Their files were read, not edited. The table lists every member of `CharacterLoader.cs` and `SaveLocator.cs`.

| Today (Launcher.Model) | Replace with (Core.Saves) | Notes |
|---|---|---|
| `CharacterLoader` (class), `new CharacterLoader()` | `new SaveReaders()` | Keep one instance. Both create the name tables lazily. |
| `CharacterLoader.Load(Game game, string path)` | `SaveFiles.TryDetect(path, out var save, out var err)`, then `readers.ReadEach(save!)`, then `StartingClasses.Of(save, c.Slot)` per character | See the differences 1-3 below. |
| `CharacterLoader.Ds2ClassIds` (private) | `StartingClasses.Ds2ClassIds` | The same 8 ids. |
| `CharacterLoader.Ds2Class(file, slot)` (private) | `StartingClasses.Of(ds2File, slot).Name` | Same bytes, same result. |
| `CharacterLoader.Ds3Class(file, slot)` (private) | `StartingClasses.Of(ds3File, slot).Name` | Same bytes, same result. |
| DSR class: `reader.ReadDetails(file, slot)?.ClassName` | `StartingClasses.Of(dsrFile, slot).Name` | Same byte. No `DsrSaveReader` is needed. |
| `LoadedCharacter.MenuPosition` | `SaveSlots.MenuPosition(game, slot)`, or `CharacterSummary.MenuPosition` | |
| `LoadedCharacter.Label` | `CharacterSummary.Label` | The same text: `NAME (SL n, slot m)`. |
| `LoadedCharacter` (record) | not replaced | It pairs a `GameCharacter` with its save path and class, which is UI glue. It can keep its shape, built from `SaveRead.Characters` plus `StartingClasses.Of(...).Name`. Or the picker can use `CharacterSummary`, and `LoadedCharacter` is built only for the selected slot. |
| `LoadResult(Characters, Errors)` | `SaveRead(Save, Characters, Errors)` | `SlotError.ToString()` is `"slot N: message"`, the text `LoadResult.Errors` holds today. |
| `SaveFileRef(Game, Path, LastWriteUtc)` and `.FileName` | `FoundSave` (`Game`, `Path`, `LastWriteUtc`, `FileName`, plus `Kind`, `Folder`, `SteamAccountId`, `Length`) | |
| `SaveLocator.Find(game, documents?, appData?)` | `SaveLocations.Scan(game, roots).SavesOf(game)`. `roots` is `new SaveRoots(documents, appData)`, or omit it for the current user. Add `.ModSavesOf(game)` to also list mod saves. | See differences 4 and 5. |
| `SaveLocator.Pick(game, configured, found)` | `SaveLocations.Pick(game, configured, scan, includeModSaves: true)` keeps today's DS3 rule. Without the flag, a newer `BonfireCollection.sl2` is not picked over `DS30000.sl2`. | |
| `DataFiles.FindUp` (`GameInfo.cs`) | not replaced | Not a save function. |

A sketch of `InventoryScreen.LoadGame` on the new API (the launcher is Godot and cannot be built here, so this was not
compiled):

```csharp
readonly SaveReaders _readers = new();
...
var scan = SaveLocations.Scan(game);                                   // the current Windows user, Known Folder API
var save = SaveLocations.Pick(game, _settings.For(game).SavePath, scan, includeModSaves: true);
if (save == null) { /* "No save found" as today */ return; }
if (!SaveFiles.TryDetect(save.Path, out var opened, out var error)) { SetStatus(error!); return; }
if (opened!.Game != game) SetStatus($"{save.FileName} is a {GameNames.Short(opened.Game)} save");   // CharacterLoader never noticed this
var read = _readers.ReadEach(opened);
_characters = read.Characters.Select(c => new LoadedCharacter(c, save.Path, StartingClasses.Of(opened, c.Slot).Name)).ToList();
if (read.Errors.Count > 0) SetStatus(string.Join("  ·  ", read.Errors.Take(2)));
```

`LaunchTests.Save_locator_finds_saves_newest_first` would become:

- `SaveLocations.Scan(Game.Ds3, new SaveRoots(docs, appData))`;
- assert `[ds3a]` in `SavesOf(Game.Ds3)` and `[ds3b]` in `ModSavesOf(Game.Ds3)`;
- `Pick(..., includeModSaves: true)` returns `ds3b`, as today.

### Differences to know when switching

1. **The game is checked, not assumed.**
   - `CharacterLoader.Load(game, path)` decrypts with the tab's key. `SaveFiles.Detect` tries the name's guess first,
     then every other key.
   - A save of another game picked with "Other save…" is opened as what it really is. Check `opened.Game == game`.
   - Before, a DS3 file opened in the DS2 tab failed in `Ds2SaveFile.Parse` (observed: "does not decrypt with the DS2
     SotFS key").
   - A wrong-key file opened in the DSR or DS3 tab would be read as noise (inferred): `DsrSaveFile.Parse` and
     `Ds3SaveFile.Parse` only list the entries whose length prefix does not fit as problems; they do not refuse.
2. **Error text.**
   - When the file cannot be opened, `CharacterLoader` prefixed the file name, for example
     `"DS30000.sl2: <message>"`.
   - `TryDetect` returns `Detect`'s message instead. It starts with the full path and lists every key's rejection.
   - It catches `InvalidDataException`, `IOException` and `UnauthorizedAccessException`. Detect itself turns key
     failures, including `CryptographicException` and `ArgumentException`, into the `InvalidDataException`.
3. **Slot errors.** `ReadEach` catches the same exceptions as `CharacterLoader`: `InvalidDataException`,
   `ArgumentException`, `IndexOutOfRangeException`, `NotSupportedException` and `EndOfStreamException`.
4. **Mod saves are listed apart.**
   - `SaveLocator.Find(Ds3)` matched `*.sl2`, so `BonfireCollection.sl2` was mixed with `DS30000.sl2`, and `Pick`
     chose the newest of both.
   - `SaveLocator.Find(Dsr / Ds2)` matched only `DRAKS*.sl2` / `DS2SOFS*.sl2`.
   - Now every game lists its own file in `Saves` and every other `.sl2` in `ModSaves`. Co-op files (`.co2`,
     `.dscol`) go in `CoopSaves`.
   - Pass `includeModSaves: true` to keep the old `Pick` rule.
5. **More is found.** The scan also looks at `.sl2` files directly in the game's root folder. It also reports
   account folders that are not named like a Steam id: they are listed, with a note.
6. **The character picker can be cheap.**
   - `CharacterIndex.Read(opened)` gives name, SL, class, play time and `Label` for every slot. Run a full
     `readers.ReadSlot(opened, slot)` only for the selected character.
   - The index lists the same slots with the same name, SL and play time as the full read, and the same class as
     `MigrationSaves.StartingClass`. Tested on all four of Michael's saves (observed).

## What was not checked, and edge cases

- **Known Folder API on Windows: not run here.** This container is Linux, so `KnownFolders.Get` returns null and
  `Environment.GetFolderPath` is used. The P/Invoke compiles.
  - The GUIDs are the documented `FOLDERID_Documents` (`FDD39AD0-238F-46AF-ADB4-6C85480369C7`) and
    `FOLDERID_RoamingAppData` (`3EB685DB-65F9-4CF6-A03A-E3EF65729F3D`).
  - That it returns `C:\Users\player\OneDrive\Documents` on Michael's PC is **inferred**: OneDrive folder backup
    redirects that known folder. To check, run on his PC:

    ```powershell
    [Environment]::GetFolderPath('MyDocuments')
    ```

    .NET uses the same API on Windows.
- **`SaveRoots.ForProfile`** (another Windows user) is a guess. It uses `OneDrive\Documents` when that folder holds
  `NBGI`, and `Documents` otherwise. A folder redirected elsewhere by policy is not found. The Known Folder API only
  answers for the user running the process.
- **Bonfire Collection's save folder: unknown.** **The `.co2` extension: inferred.**
- **DSR class byte past the entry end.** `StartingClasses` reports "class byte reads -1, not 0-9". Before,
  `DsrSaveReader.ReadDetails` would throw `IndexOutOfRangeException`, and `dsc show` printed it as a slot error. This
  cannot happen on a 0x60004-byte DSR entry. No output changed.
- **Not changed** (other owners): `Core/Migration/MigrationSaves` still exists. It could forward to
  `StartingClasses.NameOf` and `SaveReaders.ReadAll`. The tests check that the results are equal on all four saves.
  README's layout table has no `Core/Saves` row yet.
