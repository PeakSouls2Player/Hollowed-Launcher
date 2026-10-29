# DSCollection

DSCollection is a launcher for **one character shared by three games**: Dark Souls Remastered (DSR), Dark Souls II: Scholar of the First Sin (DS2) and Dark Souls III (DS3). The character's stats, items, spells, armor and weapons are shared. The launcher keeps a master character. Before a game starts, it writes that character into the game's `.sl2` save. After the game exits, it reads the character back. It also tracks bosses defeated and deaths across all three games. Offline single-player only.

**Status: milestone 1 (read-only).** The project can decrypt and read all three games' saves, and it can translate stats into the shared launcher stats. It does **not write saves yet**: every reader opens files with `FileAccess.Read`, and nothing in the code saves an `.sl2`. The results of reading Michael's real saves, and what is and is not verified, are in [`docs/milestone1-results.md`](docs/milestone1-results.md).

## Layout

| Path | What |
|---|---|
| `src/DSCollection.Core/Model/GameCharacter.cs` | Shared model: `GameCharacter`, `InventoryItem`, `Loadout`, `ISaveReader` |
| `src/DSCollection.Core/Games/Dsr`, `Ds2`, `Ds3` | One save reader per game: container and crypto, layout offsets, item names, event and boss flags |
| `src/DSCollection.Core/Stats` | `StatTranslator` (launcher points to and from each game's native stats) and the starting-class tables. Design: [`docs/stat-equivalence.md`](docs/stat-equivalence.md) |
| `src/dsc` | `dsc`, the command-line save inspector |
| `vendor/SoulsFormatsNEXT` | BND4 container reading and the DS2/DS3 save keys (vendored source) |
| `data/bosses/{dsr,ds2,ds3}.tsv` | Boss lists with defeat flags and sources ([`docs/research/bosses-and-images.md`](docs/research/bosses-and-images.md)) |
| `data/ref/rownames/` | Smithbox param row names (item id to English name) for DS1R, DS2S and DS3 |
| `data/ref/*.tsv`, `data/ref/michael-code/` | Michael's item-mapping tables (DS1 to DS2, DS2 to DS3) and his DS2 save research |
| `data/saves/` | Local copies of saves for testing. **Gitignored; never committed, never written** |
| `docs/research/` | Save layout and stat research per game, with sources and what was verified |

## Build and run on Windows

You need the .NET 10 SDK. Michael already has one at `C:\Modding\EchoesOfLordran\workspace\tools\dotnet`.

```powershell
cd C:\Modding\DSCollection
$dotnet = "C:\Modding\EchoesOfLordran\workspace\tools\dotnet\dotnet.exe"   # or just: dotnet

& $dotnet build DSCollection.slnx -c Release
```

The solution file is `DSCollection.slnx`, the XML solution format that the .NET 10 SDK reads natively. The build copies `data\bosses` and `data\ref` next to `dsc.dll`, so `dsc` runs from any folder.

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

## Where the saves are

| Game | Save file |
|---|---|
| DSR | `Documents\NBGI\DARK SOULS REMASTERED\<numeric id>\DRAKS0005.sl2`. Documents may be redirected: on Michael's PC it is `C:\Users\player\OneDrive\Documents\...\12345678\DRAKS0005.sl2`. PowerShell `[Environment]::GetFolderPath('MyDocuments')` prints the real Documents folder. |
| DS2 SotFS | `%APPDATA%\DarkSoulsII\<16-hex-digit Steam id>\DS2SOFS0000.sl2` |
| DS3 | `%APPDATA%\DarkSoulsIII\<16-hex-digit Steam id>\DS30000.sl2` |
| DS3 + Bonfire Collection mod | `BonfireCollection.sl2`, the mod's own save file. The mod decides its folder; this repo has not checked where. |

`dsc` never changes a save. Even so, read a **copy** while you experiment, as `data/saves/` does. The launcher will write saves in a later milestone, and then it will keep backups.

## Honesty rules

- Every offset and flag is either verified against a real save or a primary source, or it is labelled unverified in the research docs **and** in `GameCharacter.Warnings`, which `dsc` prints.
- Save files are gitignored (`*.sl2`, `data/saves/`) and are never committed.
