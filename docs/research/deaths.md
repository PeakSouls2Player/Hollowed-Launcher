# Death counters (DSR / DS2 / DS3), research 2026-10-29

Updated 2026-10-30 (round 6) with what the bosses thread read on Michael's saves (read-only copies) and a re-read of the
copies in `data/saves`. Labels: **observed** (read in a save or a source), **inferred**, **unknown**. The `Deaths`
warnings of DsrSaveReader, Ds2SaveReader and Ds3SaveReader summarise this file.

| Game | Save offset rule | In-memory field | Confidence |
|---|---|---|---|
| DSR | unique [u32][FFFFFFFF][u32 bonfire id][2048] record; deaths = first u32; flags = deaths+0x11 | GameDataMan +0x98 (DSDeaths) | location observed (er-save-manager DSR locator agrees), meaning inferred. Michael's 5 characters read 18/0/8/55/0 (observed, `dsc show data/saves/DRAKS0005.sl2`) |
| DS2 SotFS | character entry +0x6C; candidate copy +0xBC (see "DS2 copies") | PlayerParam +0x104 (DSDeaths) / +0x1A4 TotalDeaths (DS2S-META) | observed, single source (sl2-analyzer 201->202 diff) |
| DS3 | u32 at dir[0x38].offset - 0x11, sentinel FFFFFFFF at -0x0D, last bonfire id at -0x09 | GameDataMan +0x98 Death Num (TGA CT, DSDeaths); +0x94 True Death Num | inferred (strong). On "MP" in the PC's BonfireCollection-claude.sl2 it rose 4 -> 36 with play while souls were lost (observed by the bosses thread; not a die-once proof). Re-read 2026-10-30 (read-only copies): slot 0 "MP" reads 4 at play time 0:30:40 in `data/saves/BonfireCollection.sl2` and 36 at 1:43:31 in the PC's `BonfireCollection-claude.sl2` (observed); that these are the same character played on is inferred from name, slot and play time |

Shared shape: Elden Ring (er-save-manager user_data_x.py) stores [3 gameman bytes][total_deaths_count u32][character_type=-1]...[last_rested_grace]... right before event flags. DSR and DS3 show the same [count][-1][last bonfire id] shape before flags; GameDataMan layouts of DSR/DS3 match (NG +0x78, deaths +0x98, IGT +0xA4).
Contradictions: sl2-analyzer says DS3 has no death counter (no evidence given). DS3 save may hold Death Num or True Death Num (die-once test can't tell them apart).

## DS2 copies

- **+0xBC (observed):** equal to +0x6C on all 4 of Michael's characters (2/1/0/1). `Ds2SaveReader` warns when the two
  differ. On the third-party NG+2 sample they read 196 and 33 (docs/research/save-ds2.md), so they are not plain
  mirrors on every save.
- **Inferred:** DS2S-META knows two in-memory counters (Deaths +0x104, TotalDeaths +0x1A4). +0x6C and +0xBC may be two
  different counters (for example this cycle and all cycles) that are equal on NG characters. **Unknown** until an NG+
  character of Michael's is read.
- **+0x1C6C (observed):** not a mirror, although sl2-analyzer calls it one: 0 against 2 on MIKE (it equals +0x6C on slots 2-4: 1/0/1), 286 on the sample. Do
  not use it.

## Die-once test

Offline, rest, quit, copy save (before); die once, respawn, quit, copy (after); diff whole entry for u32s that rose by 1.
- DSR: record's first u32 +1; bonfire id unchanged.
- DS2: +0x6C and +0xBC both +1. Note what +0x1C6C does (its role is unknown).
- DS3: dir[0x38]-0x11 +1; sentinel and bonfire id unchanged.

Sources: github.com/Quidrex/DSDeaths, misterj05/SBDeaths, Nordgaren/DS2S-META, The-Grand-Archives/Dark-Souls-III-CT-TGA, Hapfel1/er-save-manager, ClayAmore/ER-Save-Editor, FrankvdStam/SoulSplitter, darthdemono/sl2-analyzer.
