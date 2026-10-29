# Bosses, deaths and boss images

Research for boss tracking and death tracking across DSR, DS2 SotFS and DS3, and for whether boss pictures can be shown.
Written 2026-10-29. The data is in `data/bosses/{dsr,ds2,ds3}.tsv`.

**Short version**
- DSR and DS3 boss flags come from two independent open-source tools that agree on every boss. DS2 has no boss event flags in any source found. Its bosses are tracked by per-boss kill counters (one source).
- None of the flags or counters has been read from one of Michael's saves yet. The save-side layouts are still open (see "What is still open").
- Death counters: the in-memory locations are known for all three games. Where they sit in the `.sl2` files is not known.
- Images: no wiki licenses its boss pictures for reuse. Don't ship them or download them at build time. Michael's own screenshots, kept locally, are the safe option.

## 1. The boss tables

### Columns

| Column | Meaning |
|---|---|
| `boss_id` | Stable kebab-case id, unique per file. Never rename one; add a new row instead. |
| `name`, `area` | English name and area (the area is the in-game region, with the sub-area in brackets). |
| `dlc` | `yes` for Artorias of the Abyss (DSR), the three Crowns (DS2), and Ashes of Ariandel / The Ringed City (DS3). The `notes` column names the DLC. |
| `optional` | `yes` if the boss is not needed to reach the credits. All DLC bosses are `yes`. See "Optional" below for how reliable this is. |
| `defeat_flag` | DSR/DS3: the event flag id (decimal). DS2: the byte offset (hex, `0x…`) of the boss's kill counter. **Check `flag_kind` before using it.** |
| `source_url` | Commit-pinned source of `defeat_flag`. A second source, if any, is named in `notes`. |
| `image_page_url` | A wiki page about the boss, which has a picture. This is a link for people to follow. It does not license the picture (see section 3). |
| `flag_kind` | Added column (after the requested ones, so readers that use column positions still work). `event_flag` or `ds2_boss_kill_counter_offset`. |
| `notes` | Provenance and what is unverified, separated by `; `. |

Counts: DSR 26 bosses (4 DLC), DS2 SotFS 41 (9 DLC), DS3 25 (6 DLC).
Each fight with several bosses is one row with one flag: Ornstein and Smough, the Twin Princes, Demon Prince, King of the Storm + Nameless King, the Gravetenders, Graverobber/Varg/Cerah, and Lud and Zallen. Mini-bosses and NPC invaders are not listed.

### Sources for the flags

| Game | Source 1 | Source 2 | Result |
|---|---|---|---|
| DSR | SoulSplitter `src/SoulMemory/DarkSouls1/Boss.cs` ([link](https://github.com/FrankvdStam/SoulSplitter/blob/aeb7cbee11ffd3c0bcf3bf5eac4a861b267b5db4/src/SoulMemory/DarkSouls1/Boss.cs)), a LiveSplit autosplitter that reads these flags from game memory | DSAP (DSR Archipelago client) `source/DSAP/Resources/BossFlags.json` ([link](https://github.com/ArsonAssassin/DSAP/blob/479fff856d597bd0ce2ed71562892c80ca3ac2d5/source/DSAP/Resources/BossFlags.json)) | All 26 agree |
| DS3 | SoulSplitter `src/SoulMemory/DarkSouls3/Boss.cs` ([link](https://github.com/FrankvdStam/SoulSplitter/blob/aeb7cbee11ffd3c0bcf3bf5eac4a861b267b5db4/src/SoulMemory/DarkSouls3/Boss.cs)) | thefifthmatt's SoulsRandomizers `dist/Base/enemy.txt`, `DefeatFlag:` fields ([link](https://github.com/thefifthmatt/SoulsRandomizers/blob/0f4c316ac5728fed7db78e3a54bd307cfd43bd8e/dist/Base/enemy.txt)); the randomizer rewrites the game's EMEVD, so these come from the event scripts | All 25 agree |
| DS2 SotFS | SoulSplitter `src/SoulMemory/DarkSouls2/BossType.cs` + `scholar.cs` ([link](https://github.com/FrankvdStam/SoulSplitter/blob/aeb7cbee11ffd3c0bcf3bf5eac4a861b267b5db4/src/SoulMemory/DarkSouls2/BossType.cs)) | none found | single source |

Notes on the flags:
- **DSR:** 14 of the base-game bosses use the low "global" flags 2–16 (for example 16 = Asylum Demon, 15 = Gwyn). The rest use map flags `11xx09xx`. The DLC bosses are 11210000–11210004.
  - SoulSplitter also lists 11210063 ("Gough grounds Kalameet"), which is not the defeat flag.
- **DS3:** the flags are `1AAB08xx` per map. Where a fight has phases, the flag is set at the end of the last one. Examples:
  - Sister Friede 14500800 = after Blackflame Friede;
  - Gael 15110800 = after phase 2.
  - The Archipelago DS3 world's `Bosses.py` uses different numbers (4000800, 3300801, …). Those are the randomizer's enemy entity ids, **not** flags, so don't mix them up.
- **DS2:** no source has boss **event flags** for DS2. SoulSplitter (the reference DS2 autosplitter) tracks bosses through the game's kill counters:
  - each counter is an s32 at `bossCounters + offset`;
  - `bossCounters` is reached from `GameManagerImp` by the pointer chain 0x70 → 0x28 → 0x20 → 0x8 (`scholar.cs`);
  - "defeated" = counter > 0. The counters also count repeat kills (NG+, Bonfire Ascetic).
  - Michael's `ds2-re-notes.md` says `MapObjectBonfireParam` has boss-kill-counter fields, which fits this model.
  - DS2 bosses do set event flags somewhere in the map ESDs (the `130101` set-flag command in Michael's notes), but no list of them was found. Decoding them would be new reverse engineering.
- **BonfireCollection.sl2** (the DS2-in-DS3 mod) runs on the DS3 engine. Its bosses are DS2 bosses rebuilt by the mod, so neither table applies to it. The mod's own boss flags would have to come from its EMEVD.

### Optional
`optional` is community knowledge, not from a primary source.
- For DS2, the area and optional values follow the table on [darksouls2.wiki.gg/wiki/Bosses](https://darksouls2.wiki.gg/wiki/Bosses). It states "either the Pursuer or the Flexile Sentry must be killed", "Ruin Sentinels can be avoided by a shortcut", and so on.
- Rows where the classification was a judgement call carry `optional: community classification, unverified` in `notes`. Treat `optional` as a display hint, not a rule.

### Image page URLs
- DSR and DS3 use the Fandom Dark Souls Wiki (`darksouls.fandom.com`, which covers the whole series). DS2 uses the DS2 wiki on wiki.gg.
- Fandom refused many automated fetches, so `notes` says per row whether that page was actually fetched on 2026-10-29 or the title is only the expected one (unverified).
- All DS2 links are the hrefs on the wiki.gg Bosses page itself.

## 2. Death counters

The launcher reads saves after the game exits, so what it needs is where the death count sits **in the save**. That is unknown for all three games. The memory locations are known:

| Game | In memory (pointer chain from the exe's base) | Source | In the `.sl2` |
|---|---|---|---|
| DSR | `[[DarkSoulsRemastered.exe+0x1C8A530]+0x98]` (GameDataMan; same struct as IGT, which SoulSplitter reads at GameDataMan+0xA4) | DSDeaths `Program.cs` ([link](https://github.com/quidrex/DSDeaths/blob/2b8c91d60a6cfd5ad9c90f9c55dc69816d6a2ba0/Program.cs)) | unknown, unverified (there is no DSR save to look at) |
| DS1 PTDE (reference) | `[[DARKSOULS.exe+0xF78700]+0x5C]` | DSDeaths | — |
| DS2 SotFS | `[[[DarkSoulsII.exe+0x16148F0]+0xD0]+0x490]+0x104` (PlayerCtrl → PlayerParam) | DSDeaths | unknown, unverified |
| DS3 | `[[DarkSoulsIII.exe+0x47572B8]+0x98]` (GameDataMan) | DSDeaths | unknown, unverified |

- **Version-specific:** the base offsets above are for whichever exe build DSDeaths targets. SoulSplitter finds GameDataMan / GameManagerImp by AOB scan instead, which survives patches. If the launcher ever reads memory, it should scan the same way.
- **DS2 conflict:** DS2S-META ([`DS2SOffsets.cs`](https://github.com/Nordgaren/DS2S-META/blob/68f2fb64bf3c18ba7bf201e21835147a9aadc965/DS2S%20META/Util/DS2SOffsets.cs)) defines `PlayerParam.TotalDeaths = 0x1A4` on the same PlayerParam pointer, while DSDeaths reads `+0x104`. DSDeaths exists only to read this counter and is newer (2024 vs 2022), so it is the better bet, but this is unverified.
- **DS2 save layout:** the DS2 save is not a copy of PlayerParam. In memory VGR is at +0x8, SL at +0xD0 and souls at +0xEC (DS2S-META). In the save (Michael's `SaveDev.cs`) the attributes are at +0x24 in a different order (ADP before INT), SL at +0x3C and souls at +0x40. So the memory offset cannot be turned into a save offset.

**How to find the save offsets (recommended next step)**
- Use the same diffing method Michael used for the DS2 layout:
  1. copy the save;
  2. die once (with no souls on hand, so only the counter changes);
  3. quit to the menu and copy the save again;
  4. diff the decrypted character entry (`USER_DATA0(slot)` for DS2) and look for a u32 that went up by 1;
  5. repeat once to confirm.
- The same method finds the DS2 boss-counter block: kill a boss, diff, and look for an s32 going 0 → 1 at a spot where the counters for other bosses also sit at the `BossType` offsets.
- For DSR, saves are AES-128-CBC per `USER_DATA` entry, with the IV in the first 16 bytes and key `01 23 45 67 89 AB CD EF FE DC BA 98 76 54 32 10`. This is from SoulSplitter `DarkSouls1/Sl2Reader.cs` ([link](https://github.com/FrankvdStam/SoulSplitter/blob/aeb7cbee11ffd3c0bcf3bf5eac4a861b267b5db4/src/SoulMemory/DarkSouls1/Sl2Reader.cs), credited there to CapitaineToinon). SoulsFormatsNEXT lacks this key. It is unverified here because there is no DSR save.

**Counting across games:** each game keeps its own lifetime total per character. The launcher should store a per-game baseline when it first sees a character, then add `(current − last seen)` after each session to a shared total. A save that was swapped or restored can make the counter go down. Treat that as a reset: re-baseline, never subtract.

## 3. Boss images: licensing

| Where | What its license covers | Source |
|---|---|---|
| Fandom (`darksouls.fandom.com`) | **Text** only: CC BY-SA 3.0 Unported. Fandom says "Non-text media on Fandom should not be assumed to be available under the same license as the text." For uploads, "you should cite the source of the file, attribute the authors, and note any copyright information". Each file page carries its own license, and "uploading images … does not necessarily mean they are released under the CC-BY-SA" | [fandom.com/Licensing](https://www.fandom.com/Licensing), [community.fandom.com/wiki/Help:Licensing](https://community.fandom.com/wiki/Help:Licensing) |
| wiki.gg (DS2 wiki) | Footer: "Page content is under Creative Commons Attribution-ShareAlike 4.0 License unless otherwise noted". The same text-versus-media caveat applies | [darksouls2.wiki.gg](https://darksouls2.wiki.gg/wiki/Foyer) |
| Fextralife | No open license. The wiki pages only point to "our Terms of Use and Privacy Policy". The terms page (`fextralife.com/terms-of-use/`) could not be read (the fetch was refused by robots rules), so what it says is unverified. Treat the content as all rights reserved, and don't scrape it | [darksouls.wiki.fextralife.com/Fextralife](https://darksouls.wiki.fextralife.com/Fextralife) |
| The pictures themselves | Boss images on every wiki are screenshots or renders of FromSoftware's games. The copyright belongs to FromSoftware / Bandai Namco, not to the uploader, so the wiki uploader cannot license them under CC BY-SA. On Fandom they are normally uploaded under a fair-use claim, which covers that wiki's use, not a third party's. No FromSoftware or Bandai Namco fan-content license that would cover this was found (searched 2026-10-29; unverified that none exists) | — |

So CC BY-SA covers wiki **text** with attribution:
- name the page or authors with a link;
- name the license and link to it;
- release derived text under the same license.

It does **not** cover the boss pictures.

### Recommendation
1. **Ship no wiki images.** Do not bundle them and do not download them at build time. Either one would redistribute copyrighted game art from a launcher build.
2. **Default: Michael's own screenshots.**
   - The launcher gets a per-boss image slot: a user folder (for example `%APPDATA%/DSCollection/bosses/<game>/<boss_id>.png`), outside the repo, gitignored and never committed.
   - Michael captures each image in game (Steam F12), and the launcher can crop and scale it.
   - These are still pictures of FromSoftware's game, but they stay private on his own PC.
3. **Placeholder** when no screenshot exists: name plus a generic icon we draw ourselves, or a silhouette. Show the `image_page_url` as an "open wiki page" link, which opens in the browser and is not copied.
4. **Possible later option (unverified):** read each boss's soul item icon at runtime from Michael's own game install (menu TPF archives) and never write it into the repo. This needs research into where the icons are for each game. It is the same kind of use as reading his saves.
5. If the launcher is ever published, only (3) and art we make ourselves are safe to ship.

## What is still open
- Reading DSR/DS3 event flags from a **save** (not memory) is undecoded.
  - DS3's in-memory flag storage (SoulSplitter `DarkSouls3.cs` `ReadEventFlag`) is a tree of 1000-flag groups (128 bytes each, MSB-first bits per u32). It is reached by area and block lookups, so the save copy will need its own layout work.
  - For DS2, Michael's `SaveDev.cs` already reads the global flag blocks 10/20 at world-data +0x26D34, but no DS2 boss flags are known.
- The DS2 boss counters and all three death counters need the save-diff experiment above.
- The `optional` values marked unverified, and the image pages marked "not fetched".
