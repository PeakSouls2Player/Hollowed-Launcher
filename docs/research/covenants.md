# Covenants: where each save keeps them

Character > Covenants shows, per game, the covenant that game's character has joined and its progress in every covenant
of that game. Everything is read from that game's own save (the roster's save and slot). Covenants are never written,
synced or mapped between games. Code: `Core/Covenants` (`CovenantSave`, `CovenantTable`, `CovenantStanding`),
`Launcher.Model/Covenants/CovenantOverview`, `Launcher/UI/Shell/CovenantsPage`. Data: `data/covenants/<game>.tsv`.

| Game | Where | Evidence |
|---|---|---|
| DSR | u8 at character entry +0x163 (`DsrSaveLayout.Covenant`, P + 0x15F, block-relative): 0 none, 1 Way of White, 2 Princess's Guard, 3 Warrior of Sunlight, 4 Darkwraith, 5 Path of the Dragon, 6 Gravelord Servant, 7 Forest Hunter, 8 Darkmoon Blade, 9 Chaos Servant | DSRSave (CovenantEditor). **Real save:** Michael's slot 1 "Plato" is a Knight, a class that starts in the Way of White, and reads 1. His other four characters read 0 (2026-10-30 backup and the 2026-10-02 one agree) |
| DS2 | u8 at character entry +0xC1 (`CovenantSave.Ds2Covenant`). Ids follow DS2S-META's order (1 Heirs of the Sun, 2 Blue Sentinels, 3 Brotherhood of Blood, 4 Way of Blue, 5 Rat King, 6 Bell Keepers, 7 Dragon Remnants, 8 Company of Champions, 9 Pilgrims of Dark) | sl2-analyzer (offset); id order from memory of DS2S-META's list. **Unverified**: all 4 of Michael's DS2 characters (and 25 backups) read 0 and hold no covenant seal, so a non-zero value has never been seen |
| DS3 | the covenant item worn in equip slot 21 (`Ds3SaveWriter.CovenantSlot`; id array G+0x264), an EquipParamAccessory row below 20000: 10000 Blade of the Darkmoon, 10020 Watchdogs of Farron, 10030 Aldrich Faithful, 10040 Warrior of Sunlight, 10050 Mound-makers, 10060 Way of Blue, 10070 Blue Sentinels, 10080 Rosaria's Fingers, 10090 Spears of the Church | slot order from er-save-manager, the TGA cheat table and sl2-analyzer (save-ds3.md); row names from data/ref/rownames. **Real save**: slot 21 is empty (0xFFFFFFFF) on all of Michael's slots, as expected with no covenant item held |

**Not located:** offering counts and ranks. Neither DSR's PlayerGameData around the covenant byte nor DS2's character
entry around +0xC1 changes on Michael's saves (nobody has offered anything), and no source names them; DS3 has no source
either. So the page shows a **rank floor**: 0 for the joined covenant, raised to the highest rank whose reward is held
and given only by that covenant (`exclusive = yes` in the tables; e.g. DS2 Titanite Slab is `no`, it is also found in the
world). A covenant whose covenant-only reward is held but that is not the current one shows "joined before".
Offerings shown are the tokens **held now**, not those already given. A diff of a save before and after one offering
would locate the counters.

**Rewards** come from the Dark Souls Wiki copy the Codex uses (Fandom, CC BY-SA 3.0); each row names its page and
revision, notes are our own short summaries, and the `codex` column is a page present in the copy (each reward links to
it). Reward item ids were looked up in data/ref/rownames.

**Cross Mode writers.** DsrSaveWriter and Ds2SaveWriter never touch the covenant bytes above; the DSR/DS2 slot
provisioners clone a fresh game-written template into an empty slot (nothing to preserve). Ds3SaveWriter could empty slot
21: the item standard (`data/items/standard/item-standard.tsv`, another thread's file) lists DS3 covenant items as shared
items, so a plan from a master without the worn covenant item removed it. The writer now keeps the entry worn in slot 21
(and the slot) with a warning (`Worn_Covenant_Is_Kept_When_The_Plan_Drops_It`). Since then the standard links no
covenant item across games: its 11 cross-game covenant rows (`covenant.sunlight`, `.blue-sentinels`, `.way-of-blue`,
`.darkmoon`, `.ds1.cat-covenant-ring`) became one game-bound id per game (`covenant.<game>.<item>`, rule `world`), so
each save keeps its own covenant items exactly and none is carried on the shared master.
