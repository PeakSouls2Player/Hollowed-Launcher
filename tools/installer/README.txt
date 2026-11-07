Dark Souls Hollowed Collection @VERSION@
=======================================

One character across Dark Souls Remastered, Dark Souls II: Scholar of the First Sin and Dark Souls III.
This is an alpha: the core works, some corners are still rough. Thank you for testing it.

What you need
- Windows 10 (version 1803 or later) or Windows 11, 64-bit.
- Your own Steam copies of all three games, installed. No game files ship with the Collection.
- Steam running (online or offline mode). The Collection never plays on FromSoftware's servers.
- About 20 GB free for the mods pack.

Install
1. Put DSCollection-@VERSION@-setup.exe and DSCollection-@VERSION@-mods.zip in the same folder.
2. Run the setup. It installs for your Windows account only (no administrator prompt) into
   %LocalAppData%\Programs\DSCollection and extracts the mods pack there.
3. Start "Dark Souls Hollowed Collection" from the Start menu.
Windows may warn about an unrecognised app because the alpha is not code-signed: More info > Run anyway.

Prefer no installer? Unzip DSCollection-@VERSION@.zip anywhere, then extract the mods zip INTO that folder so a
mods folder sits next to DSCollection.exe.

Back up your saves first
The Collection backs up every save it touches, but please keep your own copy too:
    DSR: Documents\NBGI\DARK SOULS REMASTERED
    DS2: %AppData%\DarkSoulsII
    DS3: %AppData%\DarkSoulsIII

Where things live
- The launcher: %LocalAppData%\Programs\DSCollection (removed by the uninstaller).
- Settings, the shared character, travel backups, caches: %LocalAppData%\DSCollection (kept unless you tick the box
  when uninstalling).
- The first start builds each world's 3D hub from your own game files; that start takes about a minute.

Known open items in this alpha
- Dark Souls Remastered: Start on a physical controller may not open the in-game menu yet.
- Some Dark Souls III spell effects are still being checked against the original game.
- The Codex's Dark Souls II character plates are being checked.
- PvP / Arena is work in progress and greyed out.
- Online co-op servers are not hosted yet; play offline.
- Updates are not set up in this build: install a newer alpha over this one.

Reporting a problem
Say what you clicked, which game, and attach a screenshot. The launcher log is %AppData%\Godot\app_userdata\DSCollection\logs\godot.log.

Licences: see THIRD-PARTY-NOTICES.txt. Dark Souls is a trademark of FromSoftware / Bandai Namco Entertainment;
this is an unofficial fan project, not affiliated with them.
