# Mod mount, DS2: Echoes of Lordran

Date: 2026-10-30. Research only, no code. Scope: what a Collection launch of DS2 has to place in the game folder for Echoes
of Lordran to load, what the loader itself writes there, and how to mount and unmount it for one session (the lead's
"mount for the session" decision). Read on Michael's PC (`player-pc`) through `device_bash`, read-only. The Steam DS2
folder itself is not readable from here, so anything about what is in it *now* is inferred.

Labels: **observed** (read in a file or log on the PC), **inferred** (follows from code or logs, not seen happen),
**unknown**.

Sources (all under `C:\Modding\EchoesOfLordran\`):

- loader source `repo\src\loader\*.c` (v2.11-seam13 tree) and `workspace\data\sandbox\wall12\src\loader\` (the build that
  is installed; the two differ only in `LORDRAN_DEV_PACK` and the `W=` path in `build.bat`, observed by `diff -rq`);
- `game-folder-files\DS2-Game\` (Michael's copy of the game-folder install set);
- `workspace\HANDOFF.md` (top entry "10/20 12:00 INSTALLED"), `workspace\src\run-ds2.ps1`, `workspace\src\test-install.ps1`,
  `workspace\data\sandbox\bot12\src\route-bot.ps1`, `workspace\saves-backup\`, `repo\README.md` (install step 6);
- `workspace\data\sandbox\wall12\pack\` and its `gearport-backup\merge.log`;
- `workspace\bin\ds2s\DarkSoulsII.exe` (pristine exe copy, strings only).

## 1. How the loader finds `lordran\` and the pack

`main.c` `init()` runs in `DllMain(DLL_PROCESS_ATTACH)` (observed):

1. `dir` = the folder of **the DLL's own file** (`GetModuleFileNameW(self)`), not the exe's folder.
2. `lordran_dir` = `dir + "lordran\"`; `CreateDirectoryW(lordran_dir)` is called on every start.
3. Log: `lordran\lordran.log`, opened `CREATE_ALWAYS` (rewritten at every start, shared for reading).
4. `find_pack()`, first match wins:
   1. `pack=` in section `[lordran]` of `lordran\lordran.ini` (`GetPrivateProfileStringW`, the value is used as is);
   2. `lordran\pack\` if it exists;
   3. the build's `LORDRAN_DEV_PACK`; in the installed build that is
      `C:\Users\player\Documents\bonfire-bridge\data\lordran\pack` (observed in the DLL's strings), a folder that **no longer
      exists** (observed: `~/mnt/player/Documents` has no `bonfire-bridge`).
5. `read_config(pack)` reads `<pack>\loader.ini` `[loader]` switches.
6. Installs, depending on those switches: the archive-device hooks (`vfs.c`, serves `gamedata:` / `*lq:` files from
   `<pack>\<device>\...`), the loose-file redirect (`winfs.c`), the regulation check (`regulation.c`), autopilot,
   `lr_mapcap_set_dir`, entry item.

**The pack path can be absolute** (observed: Michael's `lordran.ini` holds an absolute path and the logs show it
used, e.g. `content pack: C:\Users\player\Documents\bonfire-bridge\data\sandbox\merge13\pack\ (found)`). So `lordran\`
can stay tiny: it needs only `lordran.ini`. Limits (observed in code): `pack` buffer is `MAX_PATH` (260); a trailing
`\` is added if missing; a relative value would be resolved against the process's current directory (inferred, not
recommended). If the pack folder is missing, the loader logs `MISSING - nothing will be redirected` and the game runs
with no Lordran content (observed in `vfs.c`). This is one way a "Collection" launch boots vanilla without crashing.

### The current pack

- `game-folder-files\DS2-Game\lordran\lordran.ini` (observed, 150 bytes, sha256 `040b2fc6…`):
  ```
  ; session 11: wall12 pack (merge13 + walkability fixes; seam13 dll)
  [lordran]
  pack=C:\Modding\EchoesOfLordran\workspace\data\sandbox\wall12\pack
  ```
- HANDOFF top entry: "10/20 12:00 INSTALLED (via game\lordran\lordran.ini pack=): `data\sandbox\wall12\pack` … dll = seam13
  v2.11" (observed). **wall12 is the current pack** (observed).
- The pack is live and still changing: GearPort merged the DS3 gear port into it on 2026-10-29 22:10-22:43 and
  2026-10-30 05:09 (observed, `wall12\gearport-backup\merge.log`: 1814 rows, 461 shop rows, 62 spell events, 1518 model
  and icon files, 355 ported attacks; the files it replaced are kept in `gearport-backup\`). `pack\title\enc_regulation.bnd.dcx`
  is dated 2026-10-30 05:09. So the ported DS3 gear for DS2 lives in this pack, not in the game folder.
- Size: 9.1 GB, 5852 files (observed). Top level: `gamedata\`, `partslq\`, `lordran-ai\`, `lordran-chr\`,
  `lordran-debug\`, `lordran-h2\`, `title\` (`enc_regulation.bnd.dcx` + `sound\*.fsb`, 36 files), `lordran\`
  (`devkit.ini`, `gestures.ini`), `loader.ini`, build and verify logs.
- `pack\loader.ini` (observed): `device_hooks=1 archive_redirect=1 loose_redirect=1 log_opens=0 dump_regulation=0
  regulation_check=1 autopilot=0 map_cap=0`.
- **The pack is a dev-kit build** (observed: `pack\lordran\devkit.ini` exists; `devkit.c` says "TEST BUILDS ONLY").
  With it the loader gives every character a Dev Kit goods item (60358000) that hands out 57 item lots when used.
  Together with the Echo of Lordran entry item (60357000, `entry.c`, given to every character without one), the read-back
  will find these two items in the DS2 slot (inferred). The read-back or item mapping should drop them, or Michael
  should be asked whether the Collection should run a non-dev-kit build.

**The game folder's `lordran.ini` is probably stale** (inferred): the copy in `game-folder-files` was edited on
2026-10-29 15:41:38, at the same minute that every `report.md` under `workspace\data\scratch\route-bot\` was rewritten.
That looks like a search-and-replace of `C:\Users\player\Documents\bonfire-bridge` to `C:\Modding\EchoesOfLordran\workspace`
when the workspace moved. The copy in the game folder (if it is still there) would still point at the old path. The loader
would then fall back to the missing dev pack and run with no content. The mount below writes its own `lordran.ini`, so it
does not depend on this file.

## 2. Every file the loader reads or writes in the game folder

`<exe dir>` = `<DS2 install>\Game\` (`LauncherSettings.ExeDirOf(Ds2)`). Observed in the logs:
`exe=C:\Program Files (x86)\Steam\steamapps\common\Dark Souls II Scholar of the First Sin\Game\DarkSoulsII.exe`.

| Path (in `<exe dir>`) | Who | Read / write | When | Source |
|---|---|---|---|---|
| `dinput8.dll` | Windows loads it (DS2 imports dinput8; the exe folder is searched first) | read | every start | `proxy.c` header; README step 6 |
| `lordran\` | loader | **creates** the dir | every start | `main.c:79` |
| `lordran\lordran.ini` | loader | read (`pack=`) | every start | `main.c` `find_pack` |
| `lordran\pack\` | loader | existence check (fallback 2) | when `pack=` is empty | `main.c` |
| `lordran\lordran.log` | loader | **write**, `CREATE_ALWAYS` | every start, until exit | `main.c:83`, `log.c` |
| `lordran\mapcap\` | loader | **creates** the dir | every start (`lr_mapcap_set_dir` is unconditional) | `mapcap.c:992-996` |
| `lordran\mapcap\slot<N>.bin` (+ `.tmp`, then `MoveFileEx`) | loader | read and write; save-companion data for maps 43-48 | only with `map_cap` > 42 (now 0: never) | `mapcap.c` `hk_fs_save` / `hk_fs_load` |
| `lordran\regulation-loaded.bnd` | loader | write | only with `dump_regulation=1` (now 0) | `regulation.c` |
| `lordran\control.txt` | loader | read like `tail -f`, **deleted** at start | only with `autopilot=1` (now 0) | `autopilot.c:601-678` |
| any `<exe dir>\x` that exists as `<pack>\title\x` | loader (`winfs.c`) | reads are redirected to the pack; writes go to the real path | every start | `winfs.c` |

Reads served from the pack, never written to the game folder: `<pack>\loader.ini`, `<pack>\lordran\devkit.ini`,
`<pack>\lordran\gestures.ini`, every `<pack>\<device>\...` and `<pack>\title\...` file (observed). `winfs.c` hooks
`CreateFileW/A`, `GetFileAttributes(Ex)W` and `FindFirstFile(Ex)W` in `kernelbase` and redirects only read-only opens of
paths under the game folder. So **the game's own `enc_regulation.bnd.dcx` and `sound\*.fsb` are never modified**: the
pack's copies are swapped in at the Win32 layer (observed in code; the log shows
`OS-REDIRECT CreateFileW "...\Game\enc_regulation.bnd.dcx" -> "...\pack\title\enc_regulation.bnd.dcx"`).

The loader writes no save and no file outside `lordran\` (observed: the only `CreateFileW` calls with write access in the
loader source are in `log.c`, `mapcap.c` and `regulation.c`; there is no `fopen`, `.sl2` or `APPDATA` in the loader
source).

### `userconfig.properties` belongs to the game, not the mod

`game-folder-files\DS2-Game\userconfig.properties` is 38 bytes: `App.Window.X\t=\t0` and `App.Window.Y\t=\t0` (observed).
The pristine `DarkSoulsII.exe` names `title:/userconfig.properties` next to `title:/config.properties` and
`system:/system.properties`, and holds the strings `App.Window.X` / `App.Window.Y` (observed in `workspace\bin\ds2s\`).
So it is DS2's own window-position file (observed that the exe names it; inferred that DS2 writes it). Michael copied it
along with the mod files. **Do not mount it**: leave whatever the game folder holds. (If a pack ever ships
`title\userconfig.properties`, `winfs.c` would serve the pack's copy for reads and the game's writes would still go to the
real file. wall12's `title\` has no such file, observed.)

### Other files in the DS2 folder that are not Echoes'

Seamless Co-op is installed in `Game\` (observed indirectly: `run-ds2.ps1 -Seamless` starts `$game\ds2sc_launcher.exe`;
`saves-backup\ds2sc_settings.ini.orig` is a copy of its settings). It is not part of this mount and must not be touched.
Its settings say `save_file_extension = co2` (observed). So a launch **through Seamless** plays `DS2SOFS0000.co2`, not
`.sl2`. That is the multiplayer thread's concern. It matters for the save sync if a Collection DS2 launch goes through
Seamless.

## 3. Is `game-folder-files\DS2-Game` the current install set?

The table gives SHA-256 values (16-digit prefix), sizes and dates (all observed):

| File | sha256 | Size | mtime | Version string |
|---|---|---|---|---|
| `game-folder-files\DS2-Game\dinput8.dll` | `fd02b4ae3800d303` | 195,584 | 10-19 19:18 | `Lordran loader v2.11-seam13` |
| `workspace\data\sandbox\wall12\src\loader\build\dinput8.dll` | `fd02b4ae3800d303` | 195,584 | 10-19 22:34 | same |
| `…\sandbox\seam13\…`, `merge13`, `npc12`, `cull12`, `fog12`, `fog13`, `brk12` builds | `fd02b4ae3800d303` | 195,584 | 10-19 | same |
| `workspace\data\scratch\route-bot\<8 runs>\backup\dinput8.dll` (what was in the game folder before each bot run on 10-20) | `fd02b4ae3800d303` | 195,584 | | same |
| `workspace\src\loader\build\dinput8.dll` (main tree build, **stale**) | `651bbb4778105b72` | 117,248 | 10-17 19:47 | `v2.9` |
| `workspace\data\sandbox\bot12\src\loader\build\dinput8.dll` (route bot, test only) | `edf5d54af06869ca` | 204,288 | 10-20 04:57 | `v2.12-bot12` |
| `saves-backup\dinput8-base40.dll` | `4496f593f2f1117d` | 187,904 | 10-19 07:02 | merge12 / v2.9-tae12 |
| `saves-backup\dinput8-base39.dll` | `b50af87b444dd165` | 183,808 | 10-19 03:26 | merge11 |
| `saves-backup\dinput8-installed.dll` | `f4e40f02115d5b45` | 107,008 | 10-03 06:27 | Oct-3 build |
| `saves-backup\dinput8-v2.5-before-s4.dll`, `-v2.6-before-s5.dll` | `95741fc3…`, `f64480f4…` | 93,696 / 96,768 | 10-03 | v2.5 / v2.6 |

Full hashes: seam13 `fd02b4ae3800d3031ce7ac661fdadf0333a0b1fb5e3093ed29377e3eeada07b8`, bot12
`edf5d54af06869ca91f4e002da677e67e6fc72cab8feb22241902c617e5106d1`, base40
`4496f593f2f1117dcdcde8ef141749f93cca693d9b65f62552b678074389f144`, base39
`b50af87b444dd1657d09bf19be2184c1439cbb9847cf76689be7d5530590bc8b`, installed-Oct3
`f4e40f02115d5b45b5926ecff5235f3400c560a0f413924ec5c04c31bf077a3f`.

Conclusion: **yes, `game-folder-files\DS2-Game\dinput8.dll` is the current build** (v2.11-seam13, the one HANDOFF calls
installed with wall12). It is also what the route-bot runs found in the game folder and put back (observed). The main
tree's `workspace\src\loader\build\dinput8.dll` is older (v2.9) and must not be used. The rest of
`game-folder-files\DS2-Game\lordran\` is leftover runtime state, not install content (observed):

- `lordran.log` (14,405 B) is from a **bot12** run (`v2.12-bot12`, `merge13` pack, `autopilot=1`), aborted 10-20 11:52;
- `control.txt` holds autopilot commands (`key RETURN 200`), used only with `autopilot=1`;
- `regulation-loaded.bnd` (9.2 MB, 10-02) is a `dump_regulation=1` dump;
- `mapcap\` is empty.

The only install content is `dinput8.dll` plus a `lordran.ini` with `pack=`. Michael's folder was put together on 10-20
around 15:52 (copy times) and its `lordran.ini` was rewritten on 10-29 (section 1).

## 4. Saves: does Echoes redirect them?

**No** (observed). The loader has no save hook and names no `.sl2`. The only DS2 save in
`%APPDATA%\DarkSoulsII\0110000100bc614e\` is `DS2SOFS0000.sl2` (8,251,680 B, 10-30 05:07; observed). HANDOFF and
`run-ds2.ps1` treat that file as the "real save" Echoes plays on (`-TestSave` swaps it). The loader's only save-adjacent
state is `lordran\mapcap\slot<N>.bin`, which is off (`map_cap=0`).

Consequences:

- Classic and the Collection share `DS2SOFS0000.sl2`. The Classic thread's rule ("park the game's own save only when it is
  the Collection's save") therefore **does** park it for DS2 (unlike DS3 with Bonfire's `BonfireCollection.sl2`).
  That is the existing `ClassicFiles.For` behaviour, so nothing needs to change.
- A Seamless launch plays `DS2SOFS0000.co2` (section 2). That is not Echoes' doing.
- If `map_cap` is ever turned on, `slot<N>.bin` must persist across sessions next to the save. A junctioned `lordran\`
  (section 6) keeps it, because it is written into the junction's target.

## 5. Would the loader work under another name or outside the exe folder? (future injection launch)

Not as built. Four things tie it to "dinput8.dll in the exe folder":

1. **`lordran\` and `game_dir` come from the DLL's own folder** (observed, `main.c` `init`: `dir` from
   `GetModuleFileNameW(self)`, then `lr_winfs_install(pack, dir)`). Loaded from, say, `%LOCALAPPDATA%\DSCollection\...`,
   `lordran\` would sit next to the DLL, which is fine and keeps the game folder clean. But `winfs.c` would watch the
   wrong folder: `<exe dir>\enc_regulation.bnd.dcx` and `sound\*.fsb` would no longer be redirected. DS2 would load the
   **vanilla regulation** with the pack's gamedata (inferred: missing DS1/GearPort param rows, so likely crashes or
   invisible items). Fix: take `game_dir` from `GetModuleFileNameW(NULL)`.
2. **The per-frame work hangs off the `DirectInput8Create` proxy export** (observed, `proxy.c` + `autopilot.c:150-162`).
   The game's `DirectInput8Create` call goes through the proxy, which hooks the keyboard's `GetDeviceState`. That hook
   runs `lr_entry_tick` (Echo item), `lr_devkit_tick`, `lr_mapcap_tick`, `lr_travel_tick` (Lordran Travel page),
   `lr_gesture_tick`, `lr_nmbpool_install` (Morpheme pool growth, crash at exe+5f6634 otherwise),
   `lr_dummyguard_install` (crash at exe+b35dae otherwise) and `lr_stream_tick` (DS1 seam streaming). Under another name
   the game calls System32's dinput8 directly and **none of these install**. Inferred result: no Travel page, no Echo
   item, and the crash guards are missing in DS1 areas. Fix: MinHook System32 `dinput8!DirectInput8Create`, or pick
   another per-frame hook.
3. **Timing**: the vtable hooks must be in place before the first archive open. In the bot12 log the loader started at
   11:51:44.517, the first archive redirect came at 45.747 and the regulation load at 45.971, i.e. ~1.2-1.5 s after start
   (observed). `GameBooter`'s late `CreateRemoteThread(LoadLibraryW)` after the process appears is racy against that
   window (inferred). An injection launch would need a suspended start (`CREATE_SUSPENDED`, inject, resume). DS2's exe is
   SteamStub-wrapped (observed: the workspace keeps a pristine and an `*.unpacked.exe` copy and uses Steamless). Whether a
   direct `CreateProcess` of `DarkSoulsII.exe` works without Steam relaunching it is **unknown**.
4. The exe-version guard is fine in any load mode: `lr_patch_vtable` checks expected RVAs (DS2 v1.0.3.0) and skips on a
   mismatch (observed in `lordran.h` / log lines "hooked vtable rva …").

Recommendation: keep the `dinput8.dll` proxy in the exe folder for now, mounted per session. An injection launch is
possible later, after three source changes in Michael's loader: exe dir for `game_dir`, a hooked `DirectInput8Create`,
and an ini path that does not depend on the DLL's folder. Michael owns that source, so it needs his OK. `dscboot.dll`
(GameBooter) stays as it is: the loader hooks `XInputGetState` only with `autopilot=1` (observed, `lr_autopilot_hook`
is called only then), so it does not overlap with dscboot's XInput hook. MinHook would chain the two anyway.

## 6. Recommended DS2 mount

Mount set (`<exe dir>` = `ExeDirOf(Ds2)` = `<install>\Game\`):

| Game-folder entry | Kind | Source (`ModSources.SourceOf(Ds2, rel)`) | Unmount check |
|---|---|---|---|
| `dinput8.dll` | **copy** (195,584 B; small file rule) | setting, default `C:\Modding\EchoesOfLordran\game-folder-files\DS2-Game\dinput8.dll` | remove only if sha256 equals the journal's (expected `fd02b4ae…` today) |
| `lordran\` | **directory junction** (`mklink /J`) | a **launcher-owned** folder, e.g. `%LOCALAPPDATA%\DSCollection\mods\ds2\lordran\`, holding a launcher-written `lordran.ini` | remove only if it is still a reparse point whose target equals the journal's; delete the **link** (`Directory.Delete(path)` non-recursive on the reparse point, or `RemoveDirectoryW`), never recurse |

The pack itself (9.1 GB) is **not mounted**: `lordran.ini`'s absolute `pack=` reaches it in place. Setting: pack path,
default `C:\Modding\EchoesOfLordran\workspace\data\sandbox\wall12\pack`, checked at mount: the folder exists, and it has
`loader.ini` and `title\enc_regulation.bnd.dcx`.

Why a junction to a launcher-owned folder rather than a real `lordran\` dir or a junction to Michael's
`game-folder-files\DS2-Game\lordran`:

- The loader **creates and writes** inside `lordran\` on every start (`lordran.log`, `mapcap\`). With a real folder, those
  are files the journal did not place, so unmount could not remove the folder and would leave it behind. With a junction,
  every runtime write lands in the target and unmount removes one link (inferred from section 2).
- `lordran.ini` must hold the right pack path. Michael's copy may be stale (section 1), and the launcher must not write
  into his mod folders. A launcher-owned target lets the launcher regenerate `lordran.ini` from the setting before each
  mount. Write it as ASCII, or as UTF-16LE with a BOM if the path is not ASCII (`GetPrivateProfileStringW` reads both).
- Its `lordran.log` stays readable after the session (see the check below).

Mount steps (Collection, after `PlayModeStep` and the difficulty step, before the start):

1. Refuse if `DarkSoulsII.exe` is running.
2. Write `<target>\lordran.ini` = `[lordran]\r\npack=<pack>\r\n`. Validate the pack (above).
3. If `<exe dir>\dinput8.dll` exists:
   - if it is the journal's own (recovery), carry on;
   - if its hash is a known Lordran build (section 3 list), park it in a journal-owned folder inside the install, e.g.
     `<install>\Game\.dscollection-parked\<stamp>\`;
   - otherwise (an unknown DLL, maybe another mod) **refuse** and tell the user. Do not park silently.
4. If `<exe dir>\lordran` exists as a real directory (a leftover of the manual install: the old `lordran.ini`,
   `lordran.log`, maybe `mapcap\slot*.bin`), park it the same way (rename into the parked folder) and put it back on
   unmount. A junction that is not in the journal: refuse.
5. Copy `dinput8.dll`, then `mklink /J <exe dir>\lordran <target>`. Journal each entry (path, kind, sha256 or link
   target, parked original) **before** creating it, and fsync the journal.
6. Optional post-boot check (cheap, catches "boots vanilla"): once the game is up, read `<target>\lordran.log` (opened with
   `FILE_SHARE_READ` by the loader) and look for `content pack: <pack>\ (found)`,
   `loose-file redirection: ... (enabled)` and `regulation: ... (accepted)` (observed log lines). Warn if any is missing,
   or if the log is not rewritten within ~10 s of the process start (the DLL did not load).

Unmount (after exit; and recovery at launcher start-up and in every launching `dsc` command): wait until no
`DarkSoulsII.exe` is running, because the DLL is locked while it runs. Remove each journal entry that still matches. A
`dinput8.dll` whose hash changed is moved aside, not deleted, and reported. Move parked originals back. Delete the journal
last.

Classic: recover/unmount first, then `ToClassic`. **Integration warning:** `ClassicFiles.LoaderFiles` today switches
`dinput8.dll` through `ProfileSwitch` (Collection side = whatever is in place). Once the mount owns `dinput8.dll`, keep
DS2 (and DS3) `dinput8.dll`/`modengine.ini` out of `ProfileSwitch`. Otherwise a mounted DLL could be stored as "the
Collection's side" and put back after a Classic session, a permanent change to the game folder. Classic should instead
assert that no mount journal exists and that `dinput8.dll` and `lordran\` are absent.

First run (bringing the folder to vanilla): the DS2 folder is not readable from here. The in-game tests suggest
`dinput8.dll` is not there (2026-10-30, the task brief). `lordran\` may still exist from the manual install (the loader
creates it on every start). The first mount's steps 3-4 cover both cases with a parked backup. If the user wants the
leftover removed for good, that is a separate, confirmed action. The game's own files (`enc_regulation.bnd.dcx`,
`userconfig.properties`, the Seamless files) are never touched.

Difficulty / `ModSources`: `DifficultyStep` does not edit DS2 today. If it ever does, its source file is
`<pack>\title\enc_regulation.bnd.dcx` (pack-relative, not game-relative). `ModSources` would then need a
`PackOf(Ds2)` or a mapping of `title\x` to `<pack>\title\x`, and GearPort's merge (which writes the same pack, with its own
`gearport-backup\`) would have to be coordinated with it.

## 7. Open / unknown

- What the DS2 game folder holds right now (`dinput8.dll`? a real `lordran\` with an old `pack=`?). The first mount
  should log what it found.
- Whether Michael wants the Collection to run the dev-kit build (Dev Kit item) or a build without `--dev-kit`.
- Whether the Echo of Lordran (60357000) and Dev Kit (60358000) items should be excluded from the DS2 read-back.
- Whether the Collection's DS2 start goes through Seamless (`.co2` save) or Steam (`.sl2`). The multiplayer thread owns
  that choice.
- Junction creation without admin works for directories on NTFS (`mklink /J`). That is documented Windows behaviour, not
  tested on `player-pc` here, because we may not write the game folder.
