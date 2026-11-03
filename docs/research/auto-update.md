# Auto-update: the launcher and the mods pack

Date: 2026-11-03. Code: `src/DSCollection.Core/Update/`, `src/DSCollection.Launcher.Model/Update/UpdateService.cs`,
`src/DSCollection.Launcher/Update/UpdateHelperEntry.cs`, Settings > Updates (`UI/Shell/SettingsPage.Updates.cs`),
`dsc update`. Tests: `tests/DSCollection.Core.Tests/Update/` (21, Linux).

## What it does

Two products in one channel: **launcher** (the exported folder: `DSCollection.exe`, `data_*`, `data\`, dlls) and
**mods** (`mods\` beside the exe, about 17 GB / 21,000 files). Each updates on its own; a mods version can name the
launcher version it needs (`minLauncher`), and then the launcher goes first.

1. **Check** (at start when "Check for updates at start" is on, or Check now): read the signed channel index, verify the
   signature, fetch the manifest and check its SHA-256 against the index. Nothing is downloaded without a click.
2. **Plan**: compare the manifest with the disk. Files the install record lists with the same size and write time are
   trusted; anything else of the right size is hashed once. Only files we installed are ever removed.
3. **Download** (button): fetch only the missing pieces into `<root>\.dsc-update\staging`. Pieces already on disk
   (unchanged parts of an old file) are copied locally. Each piece and each whole file is SHA-256 checked. Resumable:
   verified pieces stay in `.dsc-update\cache` until the swap. Allowed while a game runs (nothing live changes).
4. **Install** (button): refused while DSR, DS2, DS3 or me3 runs, or while a game folder is still mounted
   (`UpdateGuard`). Mods swap in place; the launcher swaps through the helper (below).
5. **Roll back**: the files an update replaced are kept in `.dsc-update\rollback` until the next update. Settings has
   "Roll back mods"; the launcher rolls itself back when the new version dies within 20 s of starting. A version
   rolled back from is not offered again until a newer one is out.

## Feed format

A feed is a folder of static files, so any host that serves files over HTTPS works (Range support is used when there
and not needed):

```
channel-beta.json            {schema, channel, sequence, published, products: {launcher: {version, manifest, sha256, size, totalBytes}, mods: {...}}}
channel-beta.json.sig        base64 ECDSA P-256 / SHA-256 signature of the exact bytes above
manifests/mods-0.9.1-beta.json   {schema, product, version, minLauncher?, files: [{path, size, sha256, parts: [{blob, offset, length, sha256}]}]}
blobs/ab/ab12...ef           content-addressed bytes, at most 16 MiB each
```

- Files of 4 MiB or more are cut into 16 MiB pieces, one blob each. A small edit to a big file downloads one piece.
- Smaller files are packed together into 16 MiB blobs (so the first full mods download is about 1,100 requests, not
  21,000). A changed small file is fetched with a Range request when the server supports it.
- Files identical to any file of an earlier version, or to another file in the same version, reuse its blobs. The
  publisher writes only new blobs; old ones stay for older manifests (pruning can come later).
- `sequence` only grows: the client remembers the highest it has seen and refuses an older index (replay).

## Security

- One signature covers everything: index → manifest SHA-256 → piece and file SHA-256.
- Trusted keys are compiled in (`UpdateKeys.Trusted`). The release private key is
  `C:\Modding\keys\dsc-update-signing.pem` on Michael's PC, outside the repo. **Back it up** (password manager or a USB
  stick): without it no update can ever be published to installed launchers, short of shipping a new key by reinstall.
- Manifest paths are validated before anything is written: relative, `/` only, no `..`, drive, stream (`:`), reserved
  characters, or the updater's own folder.
- HTTPS only (plain http only to localhost, for tests).

## Swap and recovery

`UpdateTransaction.Commit` writes `journal.json` first, then for each file renames the old one into `rollback\` and
the staged one into place (same volume: renames only, no copies). If the process dies half-way, the next start
(`UpdateService.Recover`, or the helper) moves every old file back. After the swap `installed.json` records the
version and each file's write time, and `last-update.json` says what Roll back undoes.

## The launcher replacing itself

A running `DSCollection.exe` holds its exe (with the embedded .pck) and its .NET folder open. Install therefore:

1. checks the guard, copies `DSCollection.exe` + `data_*` (about 100 MB) to `%TEMP%\dsc-update-xxxx\`;
2. starts that copy with `--headless` and `DSC_UPDATE_APPLY=<install>|<pid>`, and quits;
3. the copy's module initializer (`UpdateHelperEntry`) runs when Godot loads the C# assembly, before any scene
   (checked with Godot 4.7.2 headless on Linux: the helper ran and exited in 0.5 s, no scene loaded). It waits for the
   old launcher to exit, swaps, starts the new launcher and watches it for 20 s. An exit with an error code in that
   window rolls back and starts the old launcher; the launcher shows the helper's note (`notice.txt`) in Settings.

The job travels in an environment variable because a Godot-hosted .NET does not see the process command line
(`Environment.GetCommandLineArgs` holds only the assembly; observed on Linux).

## Fit with the installer plan

The beta plan (Inno Setup launcher installer plus a separate mods download) maps onto this directly:

- The installer installs the launcher to `%LOCALAPPDATA%\Programs\DSCollection` (per-user, so the updater can write
  there without admin). Updates after that come from the feed, not a new installer.
- The first run with no `mods\` folder is just a mods "update" from nothing: the same resumable, verified download
  with a progress bar (`ModsFallback` = `0.0.0-none` offers the whole pack). No separate downloader is needed.
- A beta zip install works too: its first check hashes the local files once and adopts them.
- Release steps: export the launcher, then
  `dsc update publish --feed <feed> --product launcher --version V --from <export folder> --exclude mods --key C:\Modding\keys\dsc-update-signing.pem`
  and `dsc update publish --feed <feed> --product mods --version V --from <export>\mods --key ...`, then upload `<feed>`.
- The feed URL is `UpdateService.DefaultFeed` (null until hosting is decided), overridable by `UpdateFeed` in
  launcher.json or `DSC_UPDATE_FEED`.

## Hosting (decision for Michael)

Recommended: **Cloudflare R2** (S3-style object storage) with a public bucket URL or a custom domain.

| | Cloudflare R2 | GitHub Releases | Backblaze B2 + Cloudflare |
|---|---|---|---|
| Cost for ~17 GB + updates | about $0.10/month (10 GB free, then $0.015/GB); **no download fees** | free | about $0.10/month, free egress via Cloudflare |
| Layout | folders as-is, `rclone sync feed r2:bucket` | flat asset names, ~1,100+ assets per release, needs a URL mapping | folders as-is |
| Range requests | yes | yes (after a redirect) | yes |
| Risk | | Repo-visible; the mods pack holds files derived from the games, which invites takedowns on a public repo | |

GitHub Releases still fits the small Inno Setup installer. Nothing has been uploaded anywhere: publishing needs
Michael's OK, an account, and the feed URL put in `UpdateService.DefaultFeed`.

Note: the mods pack contains files derived from FromSoftware's games. Hosting it publicly is a legal exposure whichever
host is used; a private link for beta testers keeps it smaller.

## Not done yet

- A Home notice when an update is found (`SettingsPage.UpdateFound` event is there for the shell to use).
- Pruning old blobs from the feed.
- Code signing (SmartScreen) is the installer's question, not the updater's: the updater verifies its own signature.
