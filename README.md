# DSCollection

DSCollection is a launcher for **one character shared by three games**: Dark Souls Remastered (DSR), Dark Souls II: Scholar of the First Sin (DS2) and Dark Souls III (DS3). The character's stats, items, spells, armor and weapons are shared. The launcher keeps a master character. Before a game starts, it writes that character into the game's `.sl2` save. After the game exits, it reads the character back. It also tracks bosses defeated and deaths across all three games. Offline single-player only.

**Status: milestone 2 (writing, not yet checked in game).** The project reads all three games' saves (milestone 1, [`docs/milestone1-results.md`](docs/milestone1-results.md)) and now also writes them: it moves the character and its gear between games by writing a **new copy** of the target save. Every write re-reads its output and checks it, and the end-to-end tests round-trip every importable character of Michael's saves (14 of 15; DS2 slot 4 is refused at import) home byte-identically. Nobody has loaded a written save in a game yet: what only the game can confirm is listed in [`docs/milestone2-results.md`](docs/milestone2-results.md), "Needs in-game check", with a 20-minute test plan.

## Layout

| Path | What |
|---|---|
| `src/DSCollection.Core/Model/GameCharacter.cs` | Shared model: `GameCharacter`, `InventoryItem`, `Loadout`, `ISaveReader` |
| `src/DSCollection.Core/Games/Dsr`, `Ds2`, `Ds3` | One save reader per game: container and crypto, layout offsets, item names, event and boss flags |
| `src/DSCollection.Core/Games/*/*SaveWriter.cs` | One save writer per game (`ISaveWriter`): writes a `WritePlan` into one slot of a new copy. Layouts and checks: [`docs/research/write-dsr.md`](docs/research/write-dsr.md), [`write-ds2.md`](docs/research/write-ds2.md), [`write-ds3.md`](docs/research/write-ds3.md) |
| `src/DSCollection.Core/Migration` | The item catalog, upgrade rules, the master character (`LauncherCharacter`, the launcher file) and the `Migrator`. Design: [`docs/migration.md`](docs/migration.md) |
| `src/DSCollection.Core/Common` | Shared container, crypto and file code ([`docs/performance.md`](docs/performance.md)) |
| `src/DSCollection.Core/Stats` | `StatTranslator` (launcher points to and from each game's native stats) and the starting-class tables. Design: [`docs/stat-equivalence.md`](docs/stat-equivalence.md) |
| `src/dsc` | `dsc`, the command-line tool: `show` (read-only), `import`, `write`, `migrate`, and `character` (the launcher's one-character flow, [`docs/research/one-character.md`](docs/research/one-character.md)) |
| `src/DSCollection.Core/Games/*SlotProvisioner.cs`, `Core/Migration/NewSlotWriter.cs` | Slot provisioning: a new DSR or DS2 slot for the one character, cloned from a fresh character the game made ([`docs/research/provision.md`](docs/research/provision.md)) |
| `src/DSCollection.Launcher.Model` | The launcher's UI-free code. `Launch/` has the save sync and the offline guard; `OneCharacter/` has the one-character flow and `LauncherWiring` ([`docs/round4-results.md`](docs/round4-results.md)) |
| `vendor/SoulsFormatsNEXT` | BND4 container reading and the DS2/DS3 save keys (vendored source) |
| `data/bosses/{dsr,ds2,ds3}.tsv` | Boss lists with defeat flags and sources ([`docs/research/bosses-and-images.md`](docs/research/bosses-and-images.md)) |
| `data/ref/rownames/` | Smithbox param row names (item id to English name) for DS1R, DS2S and DS3 |
| `data/items/` | The item catalog (`master-items.tsv`, generated; `conversions.tsv` and `manual-links.tsv` are Michael's choices) |
| `data/ref/*.tsv`, `data/ref/michael-code/` | Michael's item-mapping tables (DS1 to DS2, DS2 to DS3) and his DS2 save research |
| `data/saves/` | Local copies of saves for testing. **Gitignored; never committed, never written** |
| `scratch/` | Test and command outputs (gitignored) |
| `docs/research/` | Save layout and stat research per game, with sources and what was verified |

## Build and run on Windows

You need the .NET 10 SDK. Michael already has one at `C:\Modding\EchoesOfLordran\workspace\tools\dotnet`.

```powershell
cd C:\Modding\DSCollection
$dotnet = "C:\Modding\EchoesOfLordran\workspace\tools\dotnet\dotnet.exe"   # or just: dotnet

& $dotnet build DSCollection.slnx -c Release
```

The solution file is `DSCollection.slnx`, the XML solution format that the .NET 10 SDK reads natively. The build copies `data\bosses`, `data\ref` and the item catalog (`data\items\master-items.tsv`, `conversions.tsv`) next to `dsc.dll`, so `dsc` runs from any folder.

Run it through the same `dotnet.exe`. That works even when this SDK is not the machine-wide install:

```powershell
& $dotnet src\dsc\bin\Release\net10.0\dsc.dll show "$env:APPDATA\DarkSoulsIII\<id>\DS30000.sl2"
```

`dsc.exe` in the same folder also works if that .NET is installed system-wide, or if `DOTNET_ROOT` points at `C:\Modding\EchoesOfLordran\workspace\tools\dotnet`.

For a standalone folder, run:

```powershell
& $dotnet publish src\dsc -c Release -o out\dsc
```

This puts `dsc.dll`, `dsc.exe` and `data\` into `out\dsc`.

### `dsc show`

```
dsc show <save.sl2> [--slot N] [--json] [--game dsr|ds2|ds3] [--max-items N] [--no-warnings]
```

For each character in the save, it prints:

- name, starting class, SL, the game's own stats, souls, soul memory, deaths, play time and NG+
- the stats translated into **launcher points**, plus what the launcher would write back into each game
- the equipped loadout with item names
- the inventory, grouped by category, with upgrade levels, infusions and quantities
- the bosses defeated
- every warning the reader raised (anything not verified is labelled there)

Options:

- `--json` gives the same data as machine-readable JSON.
- `--slot N` picks one character. Use the slot number `dsc` prints: DS3 numbers slots 0-9, DSR and DS2 number them 1-10.

`dsc` detects the game by trying each game's save key. It tries the key the file name suggests first, so a renamed or mod save such as `BonfireCollection.sl2` also works. `--game` skips detection.

## Writing saves: `dsc import`, `dsc write`, `dsc migrate`

```
dsc import  <save.sl2> --slot N --out <launcher.json>
dsc write   <launcher.json> --to <target.sl2> --target-slot M --out <out.sl2>
dsc migrate <source.sl2> --slot N --to <target.sl2> --target-slot M --out <out.sl2> [--character <launcher.json>] [--dry-run]
```

- **`import`** reads one character into a new **launcher file**, the master character the launcher keeps between games (stats as launcher points, souls, the shared items, and per game a link to the slot and a vault).
- **`write`** writes a launcher file into slot M of a **new copy** of the target save. The updated launcher file is written next to the copy, as `<out>.launcher.json`.
- **`migrate`** does both in one step: slot N of one game into slot M of another. With `--character`, it uses an existing launcher file instead of importing. Slot N must then be the slot that file is linked to, and what was played there is read back first.
- **`--dry-run`** (`write` and `migrate`) prints the plan and the lossy report and writes nothing.

Every write prints the plan:

- what is written;
- what is kept from the slot (keys, Estus and other game-bound items stay exactly as they are);
- what is displaced (the slot's own shared gear);
- the **lossy report**: every item with no equivalent, which goes to that game's **vault** on the launcher file and is never lost; every upgrade level converted between games; stats with no room.

Then it prints the self-checks (see the safety rules below).

Other write options:

- `--last-played` marks slot M so that the title screen's Continue loads it. Off by default. DS3 has a single source, DS2 is inferred, and DSR refuses it on Michael's file until an in-game check settles it.
- `--no-mods` and `--mods`. Items that exist only with Michael's Bonfire Collection / Echoes of Lordran mods are written by default, except into a DS3 file named `DS30000.sl2` (the vanilla game), where they are vaulted.
- `--discard-target-changes`, `--character-out <path>` and `--force`.

`dsc write --help` lists everything, including the exit codes. The slot numbers are the ones `dsc show` prints. Slot M must hold a character: the writers write into an existing character and never create one, so pick a throwaway character to write over. The one-character flow (`dsc character`, below) does not need that: it creates the DSR and DS2 slot itself.

### `dsc character` (the one character: made in DS3, kept in DSR and DS2 by the launcher)

```
dsc character create <ds3 save.sl2> [--slot N] [--replace] [--dir D]
dsc character status [--dir D]
dsc character template --game dsr|ds2 [--save <save.sl2>] [--slot N] [--accept] [--dir D]
dsc character sync --game dsr|ds2|ds3 [--save <save.sl2>] [--write] [--dir D]
dsc character readback --game dsr|ds2|ds3 [--save <save.sl2>] [--dir D]
```

This runs the launcher's own code on a launcher folder (`--dir`, default `%LOCALAPPDATA%\DSCollection`).

- **`sync --write` replaces the save in place**, as a launch does: a backup first, every check, then an atomic replace.
- The first sync into DSR or DS2 asks once which fresh character of that save the new slot starts from. Answer it with
  `template --accept`.
- Example run: [`scratch/round4-ingame/README.md`](scratch/round4-ingame/README.md).

Michael's rule: a character the launcher wrote is played **offline** (Steam in offline mode), or through Seamless Co-op or
the private server, and never on FromSoftware's servers.

Example, MIKEBTC from DSR into DS3. These are the files of the in-game test in `docs/milestone2-results.md`:

```powershell
dsc import DRAKS0005.sl2 --slot 4 --out mikebtc.json
dsc write mikebtc.json --to DS30000.sl2 --target-slot 2 --last-played --dry-run
dsc write mikebtc.json --to DS30000.sl2 --target-slot 2 --last-played --out DS30000-mikebtc.sl2
#   -> DS30000-mikebtc.sl2 and DS30000-mikebtc.launcher.json
```

### Safety rules

- **An input is never written.** `--out`, the launcher file next to it and `<out>.rejected` must each differ from every input (by full path, ignoring case and following symbolic links). dsc checks every input's SHA-256 again at the end and prints the result.
- **An existing file is never replaced** unless you pass `--force`. That includes `<out>.rejected`, where a writer keeps a file that failed its checks.
- **The self-checks are always printed:**
  - the writer's own checks, warnings and problems;
  - dsc's independent checks: a BND4 walk (same length, every MD5 valid, only the expected entries changed), a re-read of the written slot compared field by field with the plan, every other slot unchanged, and the launcher file re-read.
  - If a dsc check fails, the output is moved to `<out>.rejected` and no launcher file is written (exit 7).
- **A refusal writes nothing** (exit 5). This covers a stat block that does not add up, a slot that changed since the launcher last wrote it, an unverified layout and an unconfirmed last-played byte.
- **Work on copies, and back up your real saves.** Play written saves **offline**: edited characters are a ban risk on FromSoftware's servers.

### The launcher file

The launcher file is a JSON file (`"format": "dscollection-launcher-character"`, `"formatVersion": 2` since round 4; a version 1 file is read and upgraded, `ItemCatalogUpgrade`; [`docs/migration.md`](docs/migration.md), section 3). It holds the master character and, per game, its link to a slot and its vault.

**It lives wherever you put it.** dsc has no default folder: `import` writes it at `--out`, and `write` / `migrate` write the updated one next to the new output save, or at `--character-out`. The suggested place is `%LOCALAPPDATA%\DSCollection\characters\<name>.json`, next to the auto-boot settings that `Core/Launch` keeps in `%LOCALAPPDATA%\DSCollection\`. Keep it out of the game save folders and out of `data/saves/`.

After `dsc write` or `dsc migrate`, the updated file is `<out>.launcher.json`, next to the new save, and the file you passed is left as it was. The new file describes the new save. Copy the new save into the game folder first, and only then use the new launcher file from that point on. If you throw the new save away, keep using the old launcher file.

## Where the saves are

| Game | Save file |
|---|---|
| DSR | `Documents\NBGI\DARK SOULS REMASTERED\<numeric id>\DRAKS0005.sl2`. Documents may be redirected: on Michael's PC it is `C:\Users\player\OneDrive\Documents\...\12345678\DRAKS0005.sl2`. PowerShell `[Environment]::GetFolderPath('MyDocuments')` prints the real Documents folder. |
| DS2 SotFS | `%APPDATA%\DarkSoulsII\<16-hex-digit Steam id>\DS2SOFS0000.sl2` |
| DS3 | `%APPDATA%\DarkSoulsIII\<16-hex-digit Steam id>\DS30000.sl2` |
| DS3 + Bonfire Collection mod | `BonfireCollection.sl2`, the mod's own save file. The mod decides its folder; this repo has not checked where. |

`dsc show` never changes a save, and `dsc write` / `dsc migrate` only ever write a **new** file. Even so, work on a **copy** while you experiment, as `data/saves/` does, and back up the game's save folder before you copy a written save into it.

## Honesty rules

- Every offset and flag is either verified against a real save or a primary source, or it is labelled unverified in the research docs **and** in `GameCharacter.Warnings`, which `dsc` prints.
- Save files are gitignored (`*.sl2`, `data/saves/`) and are never committed.
- Anything only the game can confirm is listed as "needs in-game check" (`docs/milestone2-results.md`) and is never presented as verified.

## License and game content

This project is licensed under the GNU General Public License v3 (see `LICENSE`), because it includes [SoulsFormatsNEXT](vendor/SoulsFormatsNEXT), which is GPLv3. Third-party components and their licenses are listed in `THIRD-PARTY-NOTICES.txt`.

Dark Souls is a trademark and work of FromSoftware, Inc. and Bandai Namco Entertainment Inc. This is an unofficial fan project. No game files are in this repository: the bonfire and PvP arena pictures (`data/bonfire-art`, `data/pvp/previews`) and the DSR area banner strips are left out, and the launcher shows its fallback when they are missing. `tools/bonfire-art` can rebuild the DS3 pictures from your own copy of the game.
