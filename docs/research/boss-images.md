# Boss images: license check (2026-10-29)

A short check that backs up section 3 of `bosses-and-images.md` (the wiki-by-wiki table is there). Both say the same:
do not ship wiki boss pictures.

Observed
- darksouls2.wiki.gg footer: "Page content is under Creative Commons Attribution-ShareAlike 4.0 License unless otherwise noted."
- darksouls2.wiki.gg/wiki/Dark_Souls_II_Wiki:Copyrights: "All textual and graphical content ... that we may lawfully license is licensed to you under CC BY-SA 4.0." No mention of fair use or game assets.
- Boss infobox image for The Last Giant is File:The_Last_Giant.png (a screenshot/render of the game).
- wiki.gg File: pages and api.php are robots-disallowed for automated fetchers; curl to wiki.gg is blocked from this container.
- fextralife terms page is robots-disallowed (not read).
- No FromSoftware/Bandai Namco fan-content policy covering reuse of game imagery was found.

Inferred
- Boss screenshots/renders are FromSoftware / Bandai Namco copyright. The wikis' CC BY-SA grant covers only what they "may lawfully license", so it does not license game imagery to us. Wiki text (names, descriptions) is CC BY-SA 4.0 and reusable with attribution + share-alike.
- Hotlinking or scraping wiki.gg images at runtime would run against their robots policy.

Recommendation
- Do not bundle wiki boss images in anything distributed.
- Generate images from the copy of each game the player owns at runtime: boss-soul item icons (and DS3/DSR menu textures) extracted from the installed game's menu TPF/texture archives with SoulsFormats, cached locally, never shipped. Same approach as item icons for the inventory screen.
- Personal, never-distributed build on Michael's own PC: using wiki images he saves himself is his call and low risk, but keep them out of the repo.
- If wiki text is used (boss descriptions), credit the wiki and note CC BY-SA 4.0.

Unknown
- Per-file license templates on wiki.gg File: pages (not fetchable here).
