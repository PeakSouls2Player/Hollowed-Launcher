# Mod mount, DS3: Bonfire Collection through me3

Date: 2026-10-30. Research only, no code. Scope: how a Collection launch of DS3 loads Bonfire Collection and GearPort's
ports without placing anything in the DS3 folder. The lead decided that DS3 boots through me3 (Mod Engine 3,
garyttierney/me3) with a profile the launcher generates. This doc covers the profile fields, the command line, what me3
does with the save and with online play, how dscboot.dll fits in, and what the other threads have to change. Everything on
Michael's PC (`player-pc`) was read through `device_bash`, read-only. Nothing was launched or written. The DS3 folder is not
readable from here.

Labels: **observed** (read in a file or log on the PC, or seen in a run log), **source** (read in me3's own source code at tag
`v0.13.0`, the version installed on the PC, but not seen happen), **inferred**, **unknown**.

Sources:

- PC: `C:\Modding\BonfireCollection\tools\me3\` (`bonfire-ds3.me3`, `bonfire-ds3-test.me3`, `launch-bonfire-ds3.bat`,
  `v0.13.0\bin\{me3.exe, me3-launcher.exe, me3_mod_host.dll}`).
- PC: `C:\Modding\GearPort\_transfer\casts-test3\` (`casts3.me3`, `launch-casts3.bat`, `dsc-boot-console.txt`,
  `dscboot-this-run.log`, `results.md`, `game-folder-changes.txt`, `modroot\`).
- PC: me3's logs, `%LocalAppData%\garyttierney\me3\data\logs\{bonfire-ds3, bonfire-ds3-test, casts3, test-A..E}\*.log`
  (22 runs, 2026-10-27 to 2026-10-30).
- PC: `C:\Modding\BonfireCollection\src\BonfireCollection\Commands\Package.cs` (how `package\bonfire` is made), and the trees
  `data\ds3-build\` and `data\ds3-build\package\bonfire\`.
- PC: `C:\Modding\GearPort\out\ds3\`, `%APPDATA%\DarkSoulsIII\0110000100bc614e\` (listing only).
- me3 at tag v0.13.0 (`raw.githubusercontent.com/garyttierney/me3/v0.13.0/...`): `docs/configuration-reference.md`,
  `schemas/mod-profile.md`, `docs/user-guide/{creating-mod-profiles,faq,troubleshooting}.md`, `CHANGELOG.md`,
  `crates/cli/src/commands/launch.rs`, `crates/cli/src/db/profile.rs`, `crates/launcher/src/{main,game,steam}.rs`,
  `crates/mod-host/src/{lib,savefile,skip_logos}.rs`, `crates/mod-host/src/host/game_properties.rs`,
  `crates/mod-host-assets/src/mapping.rs`, `crates/mod-host-assets/src/mapping/savefile.rs`,
  `crates/mod-protocol/src/{lib,package,dependency}.rs`. The docs site me3.help refused the fetch (robots), so its pages
  were read from the repo's `docs/` folder at the same tag.

## 0. Short answer

1. **Nothing goes into the DS3 folder.** me3 starts `DarkSoulsIII.exe` itself, injects its own host DLL from its own
   folder, and serves the mod's files from the package folders through file hooks. A DS3 Collection launch has nothing to
   mount or unmount (observed: `game-folder-changes.txt` and casts-test3's restore left the folder vanilla).
2. **ds3-build alone is not a complete package. This contradicts the brief, which calls `package\bonfire` "not needed"
   (observed).** `package\bonfire` holds 250 loadable files that `ds3-build` has only in another layout or not at all: the
   chr bnds of 62 ported enemies (`chr\c2500..c8770.{ani,beh,chr,tex}bnd.dcx`), `param\drawparam\m46_00_0000.gparam.dcx`
   and `script\talk\m46_00_00_00.talkesdbnd.dcx`. Earlier Bonfire runs requested 40 of those 62 enemies (observed).
   `package\bonfire` is still stale for everything else: 131 files differ, and `ds3-build` has 1022 newer files plus
   GearPort's 698 parts and `chr\c0000*.anibnd/behbnd`. **Recommendation:** list two packages, `package\bonfire` first and
   `ds3-build` second. In me3 the later package wins, so the live build overrides the old one, file by file. Section 3.
3. **Command line:** `me3.exe launch --profile <generated .me3> --game darksouls3 --exe <ExePathOf(Ds3)>`. Start it with no
   window and read its stderr without blocking. me3.exe **stays running until the game exits**. It shows no prompt. It
   **needs Steam running** (observed failure otherwise), and it **returns exit code 0 even when it fails** (source).
   Section 2.
4. **Save:** `savefile = "BonfireCollection.sl2"` redirects every `.sl2` the game opens under `%APPDATA%\DarkSoulsIII` to
   that name in the same folder: `%APPDATA%\DarkSoulsIII\<steamid>\BonfireCollection.sl2` (observed). The name is used
   as given, so keep `.sl2`. A `.bak` goes to `BonfireCollection.sl2.bak`. **If the file is missing, me3 silently copies
   `DS30000.sl2`, Classic's save, to make it** (source). The launcher has to make sure the file exists first. Section 4.
5. **Online:** `start_online = false`, which is also me3's default, sets the game property
   `Menu.IsEnableOnlineMode = false`. That override is in every one of the 21 DS3 run logs on the PC (observed). That it
   really keeps DS3 off FromSoftware's servers is inferred, not checked in game. The offline guard should keep requiring
   Steam offline for now. Section 5.
6. **dscboot.dll:** keep GameBooter's late injection. It worked under me3 in casts-test3: `RESULT ok after 14797ms`, with
   both me3's and dscboot's logo skips applied (observed). An me3 `[[natives]]` entry would fit as an option later, but it
   is not the default. Section 6.

## 1. What is on the PC

`C:\Modding\BonfireCollection\tools\me3\` (observed):

| File | What |
|---|---|
| `v0.13.0\bin\me3.exe` | CLI. Log line `me3: version="0.13.0" commit_id="989b5222..."` |
| `v0.13.0\bin\me3-launcher.exe` | Started by me3.exe. Starts the game suspended and injects the host |
| `v0.13.0\bin\me3_mod_host.dll` | The host DLL inside the game |
| `bonfire-ds3.me3` | `profileVersion="v1"`, `start_online=false`, `savefile="BonfireCollection.sl2"`, `disable_arxan=true`, `[[supports]] game="darksouls3"`, `[[package]] id="bonfire-collection" path="C:/Modding/BonfireCollection/data/ds3-build/package/bonfire"` |
| `bonfire-ds3-test.me3` | The same, with `savefile="BonfireCollection-claude.sl2"` |
| `launch-bonfire-ds3.bat` | `chcp 65001`, `"%~dp0v0.13.0\bin\me3.exe" launch -p "%~dp0bonfire-ds3.me3"`, `pause` |
| `me3-windows-amd64.zip` | The portable release. There is no installer and no `%LocalAppData%\garyttierney\me3\config\me3.toml`, so no global option overrides apply (observed: the folder has only `cache\` and `data\`) |

`casts-test3` (observed, results.md): `casts3.me3` is the same kind of profile, with `savefile="DSC-casts3.sl2"` and one
package, `modroot\`. `modroot` holds **junctions to the folders of `package\bonfire`** (action, chr, event, map, menu, obj,
param, parts, script, sound) plus **copies** of `ds3-build\Data0.bdt` and `ds3-build\msg\engus\*`. Run as
`dsc boot ds3 --start launch-casts3.bat --offline --overlay --dll ...\prebuilt\dscboot.dll`, it reached the world in 14.8 s.
So what was observed to work is "package\bonfire plus ds3-build's regulation and texts". GearPort's 698 parts and its
`chr\c0000*` files were **not** in that run. They have never been served by me3 in a logged run (unknown whether they load).

## 2. me3: profile, command line, process lifetime

### 2.1 Profile fields (source: `schemas/mod-profile.md`, `crates/mod-protocol/src/lib.rs`)

| Field | Type, default | Use for DS3 Collection |
|---|---|---|
| `profileVersion` | `"v1"`, required | `"v1"` |
| `[[supports]] game` | `darksouls3` or `ds3` | `darksouls3`. With exactly one game, `--game` can be left out |
| `[[packages]]` (alias `[[package]]`) `id`, `path` (alias `source`), `enabled`, `load_after`, `load_before` | list | The asset folders, laid out like the game's data tree. A relative path is relative to the .me3 file. **Several are allowed** |
| `[[natives]]` (alias `[[native]]`) `path`, `optional` (false), `enabled`, `load_before/after`, `initializer`, `finalizer`, `load_early` (false) | list | Optional: dscboot.dll (section 6) |
| `savefile` | string or null | `"BonfireCollection.sl2"` (section 4) |
| `start_online` | bool or null; null means offline | `false`, written out explicitly |
| `disable_arxan` | bool or null; null means off | `true` (dearxan, observed "Arxan is now neutered", 212 patches) |
| `mem_patch`, `mem_patch_heap_size` | null means on | leave unset |
| `debug_properties` | table | leave unset |

`load_after` and `load_before` take objects `{ id = "...", optional = true|false }`, and both keys are required (schema).
`skip_logos`, `boot_boost`, `skip_steam_init` and `exe` are **not** profile fields. They are CLI or me3.toml game options:
`--show-logos`, `--no-boot-boost`, `--skip-steam-init`, `-e/--exe`. Defaults: logos skipped, boot boost on, Steam init on
(source, `launch.rs` `GameOptions`; observed in the attach config: `boot_boost: true, skip_logos: true, skip_steam_init: false`).

### 2.2 Several packages and which one wins (source)

- `profile.compile()` makes package paths absolute and **drops a package whose path does not exist, with only a warning**
  (`specified path does not exist or is inaccessible`). The launcher must check the paths itself and refuse to start
  without them.
- The order is the declared order, unless `load_after`/`load_before` changes it (`sort_dependencies`; CHANGELOG #484
  "Consistent native and package load order").
- At attach, `VfsOverrideMapping::scan_directories` walks every package recursively, following directory junctions
  (`is_symlink_dir`). It inserts each file's path relative to the package root into a `HashMap`, so **a later package
  replaces an earlier package's file at the same path**. The last package wins.
- Packages given with `--package` on the command line are placed **before** the profile's packages, so they lose to them.
- A read error anywhere in a package tree (for example a broken junction) fails `scan_directories` with `?`, and so fails
  the whole attach (source; inferred to mean no mod files and a launcher error). Don't leave broken links inside a package.

### 2.3 Command line

```
"C:\Modding\BonfireCollection\tools\me3\v0.13.0\bin\me3.exe" launch
    --profile "%LocalAppData%\DSCollection\me3\collection-ds3.me3"
    --game darksouls3
    --exe "<LauncherSettings.ExePathOf(Game.Ds3)>"
    --online=false
```

- `-p/--profile` takes "Name of a profile in the me3 profile dir, or path to a ModProfile (TOML or JSON)". Pass an
  absolute path. The profile's file stem names me3's log folder: `data\logs\collection-ds3\<timestamp>.log` (observed
  for `casts3`).
- `--exe` is optional. Without it, me3 finds DS3 through the Steam library (observed: `exe: "C:\Program Files
  (x86)\Steam\steamapps\common\DARK SOULS III\Game/DarkSoulsIII.exe"`). Passing `ExePathOf(Ds3)` makes it start the same
  exe the launcher checks and hashes.
- `--online=false` is redundant with the profile, but the CLI overrides the profile (`profile.options().merge(cli)`), so
  it pins offline even if the profile file were edited.
- Not needed: `chcp 65001` and `pause` from the .bat (they are console cosmetics).
- `--skip-steam-init`: don't use it (see 2.4).

### 2.4 What runs, how long, and what can go wrong

The process tree is `me3.exe` → `me3-launcher.exe` → `DarkSoulsIII.exe` (source, observed in the casts3 log):

1. me3.exe writes an attach config (TOML) to `%LocalAppData%\garyttierney\me3\cache\.tmpXXXX`, creates a named pipe, and
   starts `me3-launcher.exe` with stdin, stdout and stderr null. It sets the env vars `SteamAppId`, `SteamGameId` and
   `SteamOverlayGameId` to 374320.
2. me3-launcher (a windows-subsystem app with no window) calls **`SteamAPI_Init` from the game's `steam_api64.dll`**. If
   that fails, the launch stops with `ERROR ... Steam is required to run this game`. Observed twice on the PC (logs
   `bonfire-ds3\2026-10-28_19-19-32.log`, `test-A\2026-10-27_14-06-08.log`), and the troubleshooting page says "Ensure Steam
   is running before launching me3". **Steam must be running.** With Steam in offline mode, `SteamAPI_Init` is inferred to
   succeed (the usual Steamworks behaviour). That is not checked on the PC.
3. It starts `DarkSoulsIII.exe` directly, `CREATE_SUSPENDED`, with the Game folder as the working directory. It injects
   `me3_mod_host.dll` (CreateRemoteThread + LoadLibraryW), sends the attach request, then resumes the main thread. No
   `steam://` URL is used, and the game is not restarted by Steam (observed: the pid me3 attached, 37368, is the pid
   GameBooter injected).
4. me3-launcher waits for the game to exit (`game.join()` → `child.wait()`). me3.exe copies every log line from the pipe
   to **stderr** until the launcher has exited and the pipe is empty, and then exits. **So me3.exe lives as long as the
   game** (source; observed: the console kept printing save-override lines minutes after the boot result).
5. Exit code: `launch()` returns `Ok(())` without looking at the launcher's exit status. **me3.exe exits 0 even when the
   launcher failed** (for example with no Steam). Detect a failed start by DarkSoulsIII.exe not appearing, or by an
   `ERROR` line on stderr or in the log, not by the exit code (source).
6. Ctrl-C or closing me3's console stops the monitor and kills me3-launcher. The game is not in a job object and is
   inferred to keep running. FAQ, known issue: "The game or launcher processes may not always terminate cleanly". Leftover
   `.tmpXXXX` attach configs in `cache\` (11 on the PC, observed) show that me3 was killed before its cleanup several times.
   They are harmless.
7. Prompts: me3 has none in `launch` (stdin is null). The only window is me3.exe's own console, if one is created.

What the launcher's starter should do (inferred from the above):

- `ProcessStartInfo(me3.exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true }`,
  with `BeginErrorReadLine` writing to `%LocalAppData%\DSCollection\me3\last-launch.log`. **Always drain stderr.** The host
  sends log lines through the launcher into the pipe and then into me3.exe's stderr. If nobody reads the redirected
  stderr, the chain can back up into the game's logging (inferred; the host logs a line for every save access, observed).
  The alternative is `CreateNoWindow = true` without redirecting, relying on me3's own log file.
- Before starting: check that Steam is running (the `SteamOnlineState` probe already reads that). If me3.exe exits before
  `DarkSoulsIII.exe` appears, abort right away with the me3 error line, instead of GameBooter's 90 s "did not start".
- After the start, wait on **DarkSoulsIII.exe** (as GameBooter and the read-back already do), not on me3.exe.

## 3. Which folders to serve: the layout of `ds3-build` and `package\bonfire`

`ds3-build` is Bonfire's build tree plus GearPort's install. `package\bonfire` is produced from it by
`BonfireCollection package` (`Commands\Package.cs`, observed). The package step **changes the layout**. It does not just
copy:

| Package.cs rule | Effect on the file the game requests |
|---|---|
| `foreach chrDir in chr\*\: Put(chrDir\*.dcx → chr\<name>)` | Enemy bnds live in `ds3-build\chr\c4020\c4020.anibnd.dcx` (next to `.tae`, `.HKX`, `hkx\`, `anim-slots.tsv`). The game asks for `chr\c4020.anibnd.dcx`, which only exists in `package\bonfire`. Root files of `ds3-build\chr\` (GearPort's `c0000*.anibnd/behbnd`) are **not** copied |
| map: everything except `*.tsv` | `ds3-build\map\...\nva-input.tsv` is not a game file. It is harmless |
| talk: each slot's own `script\talk\<slot>.talkesdbnd.dcx`, else **m30's vanilla talk** under the slot's name ("the bonfire couldn't be rested at", Majula 2026-10-27) | `script\talk\m46_00_00_00.talkesdbnd.dcx` exists only in the package |
| drawparam: `Rules\gparam.tsv` donors under the slot's name | `param\drawparam\m46_00_0000.gparam.dcx` exists only in the package |
| parts: only finished pairs (with the `_l` twin) | A part still being written is left out of the package, but would be served live from `ds3-build` |
| `Data0.bdt` at the package root | me3 serves the encrypted regulation (observed: `override=...\Data0.bdt`). Never a loose `param\gameparam\gameparam.parambnd.dcx`: "DS3 crashed at boot reading ours (test E)" (observed, the Package.cs comment). None exists in ds3-build (observed) |

Compared file by file (observed, 2026-10-30):

- Only in `package\bonfire`: **248 chr files (62 ids × 4 bnds)**, plus the m46 gparam and talk. The chr bnds are
  byte-identical to the copies in `ds3-build\chr\<id>\` (SHA-256 checked for c4020, c2500, c8770). Bonfire runs
  through me3 requested `chr\c7770.*bnd`, `chr\c7690.*bnd`, ... from the package: **40 of the 62 ids** appear in the logs.
- Only in `ds3-build` (at loadable paths): `chr\c0000.anibnd.dcx`, `chr\c0000.behbnd.dcx`, `chr\c0000_a9x.anibnd.dcx`
  (GearPort movesets), 698 parts (GearPort ports), 2 tsv.
- In both but different: 131 files (129 in `map\m53_00_00_00`, 2 in `msg\engus`), and `Data0.bdt` (ds3-build 897,344
  bytes, 2026-10-30 05:35, equal to `GearPort\out\ds3\Data0.bdt`; package 814,032 bytes, 2026-10-29). ds3-build has 1022
  files newer than the package's manifest. **The package's regulation must lose**: `dscboot-casts.tsv` (FP cost per spell)
  is made from GearPort's regulation (the prebuilt table and `GearPort\out\ds3\dscboot-casts.tsv` both hash `b5196537`,
  observed).
- `ds3-build` also holds non-game folders: `package\` (4418 files), `bisect\F` (3), `msg.before-equipment\`,
  `Data0.before-equipment.bdt`, and 7717 working files under `chr\<id>\`. me3 maps them under keys the game never asks
  for (`package/bonfire/...`, `bisect/...`). They cost scan time only. The whole tree is 17,011 files (inferred harmless).

**Recommended package list:**

1. `bonfire-base` = `C:\Modding\BonfireCollection\data\ds3-build\package\bonfire` (the fallback for the 250 files).
2. `bonfire-live` = `C:\Modding\BonfireCollection\data\ds3-build` with `load_after = [{ id = "bonfire-base", optional = true }]`
   (wins every conflict).
3. Optional `dsc-session` (section 7.1), loaded after `bonfire-live`.

Other options, each worse:

- (a) ds3-build alone loses 62 enemies and the m46 bonfire (inferred: they would fall back to the stock archives or fail
  to load).
- (b) A fresh `BonfireCollection package` run still lacks GearPort's `chr\c0000*` files, because of Package.cs's chr rule,
  and it is a 6.8 GB copy.
- (c) A launcher-built junction overlay like casts-test3's `modroot` is more moving parts for the same result.

If the lead keeps the decision of "ds3-build only", the Bonfire thread would first have to put the flattened chr bnds and
the m46 talk/gparam into `ds3-build` at their game paths.

**Live-build risks** (inferred):

- A converter writing a part while DS3 reads it gives a torn file. Package.cs guards against this with the `_l` twin rule,
  but the live package has no such guard. The launcher could warn when a `parts\*.partsbnd.dcx` has no `_l` twin or is
  younger than about a minute.
- A GearPort reinstall while DS3 runs may fail with a sharing violation on files the game holds open.

## 4. The save

- Path: `%APPDATA%\DarkSoulsIII\<steamid>\<savefile>`. The game's own path keeps its folder, and only the file name is
  replaced (`override_savefile_path`: `current_path.with_file_name(name)`). Observed in casts3:
  `override=C:\Users\player\AppData\Roaming/DarkSoulsIII/0110000100bc614e\DSC-casts3.sl2`. On the PC that folder now holds
  `DS30000.sl2`, `BonfireCollection.sl2` (2026-10-28) and the test saves `BonfireCollection-{claude,testA..D,vanillatest}.sl2`
  (observed). This answers README's "The mod decides its folder; this repo has not checked where".
- What is redirected: any path under `%APPDATA%\DarkSoulsIII` with extension `.sl2`, plus `<x>.sl2.bak` →
  `<savefile>.bak`. Nothing else is redirected: `GraphicsConfig.xml` and other settings are shared with Classic (source,
  `mapping/savefile.rs`). No `.bak` exists in the folder (observed), so DS3 is inferred not to write one.
- The name is used **verbatim**. me3 adds no extension and refuses names containing `\ / : * ? " < > |` or control
  characters. Keep `BonfireCollection.sl2`: `SaveLocator` lists `*.sl2` beside `DS30000.sl2`, and dsc detects the game by
  the key either way.
- **First use:** if `<savefile>` does not exist, me3 creates the folder and **copies the game's own `DS30000.sl2`** to it
  (source; also the configuration reference: "me3 copies and renames an existing base savefile"). For DSCollection that
  would silently seed the Collection save with Classic's characters. The DS3 Collection start should refuse to start when
  `BonfireCollection.sl2` is missing (or let the save-write step create it), and never rely on me3's copy.
- `DS30000.sl2` is never opened by the game during an me3 session, except for that one copy, which only reads it (source;
  observed in casts3: DS30000 hash `95EBF6DB...` before and after). This confirms the Classic thread's rule: with the
  redirect, `DS30000.sl2` belongs to Classic alone, so `ClassicFiles.For(Ds3)` parks nothing.
- me3 also hooks DS3's regulation-into-save write (`oversized_regulation_fix_for_sdt`, "skip writing the regulation to
  the savefile", applied for DS3, observed `oversized_regulation_fix: applied hooks`). What that changes in the sl2 is
  unknown. dsc reads `BonfireCollection.sl2` fine (README, round 4), so the impact is inferred to be low.

## 5. Online

- `start_online` false or unset → `game_properties::start_offline()` → `Menu.IsEnableOnlineMode = "false"` (source).
  Every DS3 run log on the PC shows `internal: { "Menu.IsEnableOnlineMode": "false" }` (observed, 21 of 21). me3's own
  claim: "By default, me3 prevents the game from connecting to the official multiplayer matchmaking servers" (configuration
  reference; CHANGELOG v0.8.x, "Dark Souls 3 support with dearxan and online play protection").
- That this keeps a DS3 session off FromSoftware's servers with Steam online is **inferred**. No one has watched the title
  screen or network for it.
- The offline guard counts any start that is not Seamless or ds3os as retail, which requires Steam offline for a
  launcher-written character (offline-guard.md section 2). **Recommendation: keep it that way.** me3's flag becomes a
  second layer. If an in-game check later shows DS3 under me3 stays offline with Steam online, the guard thread could add
  an `OffServerRoute.Me3Offline`.
- me3 skips DS3's logos by patching a step-table pointer (`skip_sprj_logos`), on every run, whatever the online state.
  With `start_online=false` that is an offline game, so it does not conflict with `AutoBootSettings.PatchLogos`. If a DS3
  Collection route ever uses `start_online=true` (ds3os), also pass `--show-logos`, so me3 does not patch code on a
  networked run.

## 6. dscboot.dll with me3

**Default: keep GameBooter as is**, with `start = () => me3Starter.Start(Ds3)`. Observed in casts3:

```
01:32:59 me3_launcher: attaching to process pid=37368      (game suspended, host injected)
01:32:59 me3_mod_host: will attempt to disable Arxan code protection
[01:32:59] Boot DLL loaded into pid 37368                  (GameBooter, CreateRemoteThread)
01:32:59 me3_mod_host: Host successfully attached ... Arxan is now neutered ... skip_logos: applied hook
01:32:59.594 dscboot: logo patch ds3-nologo applied at exe+0xbf43ef
01:33:14.253 dscboot: RESULT ok after 14797ms, 20 presses
```

- GameBooter's `WaitForNewAsync` finds the me3-started `DarkSoulsIII.exe` by name. The pid is stable because Steam does
  not restart it. Its `using (start()) {}` disposes the me3.exe handle without killing it (the game keeps running).
- GameBooter's thread got in while the game's main thread was still suspended, before me3 resumed it, and ran alongside
  dearxan's patching. It worked once (observed). That this is race-free is inferred: dscboot patches only on a unique
  pattern match, with the game's other threads suspended. Watch `dscboot.log` for `logo patch` and `state found` on the
  next runs.
- me3's own logo skip and dscboot's logo patch did not conflict (both applied, no logo frames, observed).

**Option (not default): load dscboot as an me3 native.** It fits:

- `[[natives]] path = '<autoboot>\dscboot-<hash>.dll'`, `optional = true` (a failure is only a warning, and the game still
  starts), `load_early = false`.
- me3 loads it with LoadLibrary after the game's main starts and after Arxan is neutered (`after_game_main`, source).
  dscboot reads `dscboot.ini` next to its own module, which works the same way.
- GameBooter would need a "the starter loads it" mode: Stage the DLL, then skip `DllInjector`, then wait for `RESULT`,
  with the same fallback. A second LoadLibrary of the same path would only bump the refcount, so a double load is
  harmless (inferred).
- Gains: a deterministic order after Arxan, cloaking from the first frame, and no CreateRemoteThread on a protected
  process.
- Unknown: whether dscboot's DS3 pattern scan finds unpacked code that early. One boot log answers it.

**Casts table:** GameBooter copies `dscboot-casts.tsv` from next to the DLL (`Stage`). It must match the regulation me3
serves, which is ds3-build's (section 3). It matches today (`b5196537`, observed).

## 7. What the other threads need

### 7.1 Difficulty

`DifficultyFiles.ForInstall(Ds3)` reads `Game\modengine.ini`. Under me3 that file does not exist, so DS3 gets
`(null, null)` and the step logs "no Data0.bdt, scaling skipped". **DS3 difficulty is silently off today** (observed in the
code: `AreaScaling.cs` `ForInstall`, and `DifficultyCommand` "DS3 needs Mod Engine's modengine.ini").

- Per the lead's decision, DS3's files become the source files:
  - `ModSources.SourceOf(Ds3, "Data0.bdt")` = `C:\Modding\BonfireCollection\data\ds3-build\Data0.bdt`
  - `ModSources.SourceOf(Ds3, @"msg\engus\item_dlc2.msgbnd.dcx")` = `...\ds3-build\msg\engus\item_dlc2.msgbnd.dcx`

  Those are the top package's files, so what me3 serves. There is no mount and no unmount for DS3, so the edits stay in
  ds3-build between launches, under the ledger. GearPort's reinstall of `Data0.bdt` overwrites them. The ledger already
  treats that as "changed by someone else", and the next launch writes again.
- **me3 makes a cleaner option possible:**
  1. Before each DS3 launch, copy those two files from the source into `%LocalAppData%\DSCollection\me3\session\ds3\`
     (keeping their relative paths; 0.9 MB plus 0.35 MB).
  2. Run the unchanged `DifficultyWriter` on the copies. The ledger sees source values as originals, which is correct
     because it is keyed by row and field, not by path.
  3. List that folder as package 3 (`dsc-session`, `load_after` bonfire-live).

  This way Bonfire's and GearPort's files are never edited, and "Off" just means leaving the package out. Recommended for
  DS3. The lead's in-place edit also works.

### 7.2 Classic

- DS3 needs nothing mounted, so Classic for DS3 means only "start through Steam" (`SteamStarter`).
- A leftover Mod Engine 1 `dinput8.dll` or `modengine.ini` in `DS3\Game\` crashes 1.15.2 at once, in Classic **and** under
  me3, since the game loads dinput8 from its own folder (observed: casts-test3's first attempt, `APPCRASH KERNELBASE
  e06d7363`). The start-up recovery should check DS3's `Game\` for `ClassicFiles.LoaderFiles` and refuse or park them
  for both modes.

### 7.3 Launcher settings and call sites (Godot UI, describe only)

- New settings:
  - `Me3Exe`, default `C:\Modding\BonfireCollection\tools\me3\v0.13.0\bin\me3.exe`
  - `Ds3Packages`, default the two paths of section 3
  - `Ds3Savefile`, default `BonfireCollection.sl2`
- `LauncherSettings.DefaultModRoot` (`ds3-build\package`, the private co-op password hash) should hash the folders the
  profile serves, or ds3-build at least. Otherwise two PCs with different live builds get the same password.
- The DS3 Collection starter becomes an `IGameStarter` (`Me3Starter`). It writes the profile, then starts me3 as in 2.3
  and 2.4. It is used where `SettingsStarter` is used today, for DS3 in Collection mode only. A `LaunchProgram` setting
  for DS3 would bypass it, so the UI should hide that field for DS3, or warn.
- The profile file is written by the launcher before every launch (it is not hand-edited) at
  `%LocalAppData%\DSCollection\me3\collection-ds3.me3`, with absolute paths in single-quoted TOML literal strings:

```toml
profileVersion = "v1"
# Written by DSCollection before each Collection launch of DS3. Rewritten every launch; do not edit.
start_online = false
disable_arxan = true
savefile = "BonfireCollection.sl2"

[[supports]]
game = "darksouls3"

[[packages]]
id = "bonfire-base"
path = 'C:\Modding\BonfireCollection\data\ds3-build\package\bonfire'

[[packages]]
id = "bonfire-live"
path = 'C:\Modding\BonfireCollection\data\ds3-build'
load_after = [{ id = "bonfire-base", optional = true }]

# Only when difficulty is not Off (section 7.1):
[[packages]]
id = "dsc-session"
path = 'C:\Users\player\AppData\Local\DSCollection\me3\session\ds3'
load_after = [{ id = "bonfire-live", optional = false }]
```

### 7.4 Multiplayer (open, for the multiplayer thread)

- Seamless Co-op and ds3os start DS3 their own way (`SeamlessCoopSession.Launch`, `Ds3osLauncher`), so they would boot
  without Bonfire.
- me3 can carry both: Seamless's `ds3sc.dll` as a `[[natives]]` entry (the docs say `start_online` is "not needed for
  Seamless Co-op"), and ds3os with `start_online = true` ("can be reenabled for use with private server mods like Waygate
  and DS3OS").
- Not designed here.

## 8. Open / unknown

| # | Question | Status | How to settle |
|---|---|---|---|
| 1 | ds3-build plus package\bonfire as two me3 packages loads GearPort's parts and `c0000` files and Bonfire's enemies | unknown (never served in a logged run) | One boot; `grep override=` in the me3 log for `parts\`, `chr\c0000`, `chr\c7770` |
| 2 | `Menu.IsEnableOnlineMode=false` keeps DS3 off FromSoftware's servers with Steam online | inferred | Title screen and network check, without a launcher-written character |
| 3 | `SteamAPI_Init` succeeds with Steam in offline mode | inferred | One boot with Steam offline |
| 4 | dscboot as an me3 native finds its DS3 patterns | unknown | One boot with the native option |
| 5 | The game survives me3.exe being killed, and lingering processes on exit | inferred, FAQ | Watch Task Manager once |
| 6 | Effect of me3's regulation-into-save hook on the sl2 | unknown, low | `dsc show` before and after one session |
| 7 | Steam Cloud uploads `BonfireCollection.sl2` | unknown | Look at Steam's cloud listing for DS3 |
