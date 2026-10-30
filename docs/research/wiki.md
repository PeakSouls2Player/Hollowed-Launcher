# Codex: wiki, lore and NPC questlines

Michael asked (2026-10-30) for the DS1, DS2 and DS3 wikis inside the launcher, credited, plus a lore codex and an NPC
questline tracker, usable from the in-game overlay too. This is what was checked and built.

## Sources and licenses (checked 2026-10-30)

| Source | Covers | Text license | Used? |
| --- | --- | --- | --- |
| Dark Souls Wiki, darksouls.fandom.com | DS1, DS2, DS3 (DS2/DS3 titles carry "(Dark Souls II)" / "(Dark Souls III)") | CC BY-SA 3.0 Unported (Fandom Help:Licensing) | Yes (text; pictures cached on the PC only) |
| Dark Souls II Wiki, darksouls2.wiki.gg | DS2 | CC BY-SA 4.0 (page footer) | Yes (text; pictures cached on the PC only) |
| Fextralife wikis | all | Not openly licensed; robots.txt disallows automated fetches | No |
| The games' own item texts (FMG) | all | FromSoftware's | Read at run time from the player's install, never copied into the repo |

- Fandom's license page says images and videos are not necessarily under CC BY-SA. Almost all are game screenshots
  and art (FromSoftware's). Michael asked for the pictures anyway (2026-10-30), so they are cached on his PC only
  (wiki\<source>\images), for his own use: never committed, shipped or shared, and the credit line says so.
- Attribution, per the CC BY-SA terms and Fandom's guidance: name the license, link to it, and link to the source
  page (or list its authors). Every page in the Codex ends with `WikiLibrary.CreditOf`: page link, link to the page
  history (its contributors), license link, revision and date, and a note that formatting was simplified (the
  license asks that changes be indicated).
- Share-alike: the wiki copy is CC BY-SA content kept on the player's PC under %LocalAppData%\DSCollection\wiki; it
  is not committed and not mixed into the launcher's code.

## Import

- `Core/Wiki/MediaWikiClient` reads api.php: lists every article with its latest revision (500 per request),
  fetches text and visible categories 50 pages per request, then lists redirects. One request a second, `maxlag=5`,
  Retry-After honoured, a User-Agent naming the tool (MediaWiki API etiquette).
- `WikiImporter.ImportAsync` is incremental: a second run fetches only pages whose revision changed and drops pages
  the wiki deleted. Fetched batches go to pending.jsonl first, so a stopped import resumes.
- `WikiImporter.ImportDump` reads a MediaWiki XML export instead (Fandom offers dumps on Special:Statistics).
- The cloud sandbox and the Cowork VM both get 403 from *.fandom.com, so the import runs on Michael's PC: the Codex
  page's "Download the wikis" button, or `dsc wiki import`.

## Pictures

`WikiDocument.Images` lists a page's pictures (infobox image first, then inline [[File:...]] links and galleries).
`WikiImages` fetches thumbnail links (prop=imageinfo, 480 px, 50 per request) and downloads them into the cache;
files the wiki lacks are remembered (.missing) so they are not asked for again. An import downloads each page's
main picture (`--images main`, default; `all` or `none` also work); the rest download when a page is opened. The
Lore tab prefers the game's own menu icon (DS3 unpacked data) and falls back to the item's wiki picture.

## Rendering

`Wikitext.Render` turns wikitext into Godot BBCode. Templates are not expanded (the import keeps source text, not
HTML): infobox templates become a label/value table, quote and description templates become quotes, the rest is
left out. Headings, lists, bold/italic, links (`[url=page:Title]`), tables and common HTML tags are kept.

## Lore codex

`Core/Lore/GameText` reads names, effect lines and descriptions: DSR `msg\ENGLISH\item.msgbnd.dcx` (original 10-29
plus the Remastered update 100-120), DS2 `menu\text\english\itemname.fmg` + `detailedexplanation.fmg` +
`simpleexplanation.fmg` (needs unpacked data: Bonfire Collection or Echoes of Lordran), DS3
`msg\engus\item_dlc2.msgbnd.dcx` (base + both DLCs). Upgrades and infusions sharing a description fold into one entry.
On Michael's files: DSR 821, DS2 1,253, DS3 1,733 descriptions.

`LoreCodex` marks an entry unlocked when the item (any upgrade or infusion) is in a save's inventory or its boss is
felled (boss souls), and links the same item across games by name.

## Where to get it

`Core/Wiki/ItemSources.cs` answers "where do I get this?" for an item in one game, from the pages already imported:
the item page's Availability / Location / Acquisition section (any heading level; the infobox's `found` line when
there is none), split into one way per top-level bullet, paragraph or table, each tagged Found, Drop, Merchant, Boss
soul, Trade, Reward or Starting gift from its words. Then every enemy and merchant page of that game whose Drops or
Wares list names the item (Fandom's `{{Drops}}` / `{{Wares}}` templates, the DS2 wiki's tables), unless the
availability text already links that page. Only a page about that game counts (a bare title that redirects to a
disambiguation page is retried with "(Dark Souls II)" etc.). Coverage on 2026-10-30, master catalog items with a
vanilla id: DS1 489/519, DS2 856/879, DS3 749/791; the misses are gestures, cut items and a few set pieces without
pages of their own. Shown by `UI/Codex/ItemSourcesView` under the Lore tab's entries (the item and its counterparts in
the other games) and under Character > Inventory's selected item (its home world first, then the worlds the catalog
maps it to), each with the page's credit. CLI: `dsc wiki sources <item> [--game ds3]`.

## NPC questlines

`data/npcs/npcs.tsv` (written for DSCollection) lists who to follow, where they are first met and what is easy to
miss; first_met is left empty where unsure. Steps come from the NPC's wiki page, from the first section titled like
a questline. Ticks are kept in %LocalAppData%\DSCollection\npc-quests.json, keyed by a hash of each step's text.

## Overlay

The overlay's Codex button sends `open_codex\t<query>`; `OverlayEvent.OpenCodex` carries it and
`LauncherRoot.OpenCodex(query)` raises the window on the Codex page (the launcher's overlay host still has to call it
when it is wired up).
