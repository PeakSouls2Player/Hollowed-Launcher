# Provisioning a DSR character into an empty slot (research)

Date: 2026-10-30. Thread: provision-dsr (research only). No source file was changed. This page is the only file this thread
writes. Michael's saves were read from copies and never written. Their SHA-256 values were checked before and after:
DRAKS0005 `48b28c5c`, DS30000 `0eb0694d`, DS2SOFS0000 `8a8ad45d`, BonfireCollection `87828fcd`.

**The question.** Michael decided on 2026-10-30 that there is **one** character. It is created in DS3, and the launcher keeps
DSR and DS2 copies of it behind the scenes. Today every writer refuses an empty slot. In `write-dsr.md`, "Refusals", that
case reads "free slot (creating characters is not supported)". So a DSR copy can only overwrite an existing character. This
page answers one question for Dark Souls Remastered: how can a save writer create a character in an empty slot so that it
loads in the game?

Labels follow the REA method:

- **observed**: seen here, in bytes of the copies or in runs.
- **source**: read in another tool's code. The tool is named.
- **inferred**: my reasoning from those facts.
- **unknown**: not settled.

Nobody can run DSR here, so every claim about how the game *reacts* is inferred or unknown. Those claims are listed under
"Needs in-game check".

## Short answer

Creating a DSR character is **a copy of one whole slot entry plus five small edits**. The character entry
`USER_DATA00(n-1)` is self-contained: it holds the character and the entire world state. Nothing in the file is bound to an
account. An empty slot is a zero-filled entry, observed.

To provision, clone a **fresh, game-written slot** into the first empty slot. Then fix the load-menu record, the
slot-occupied flag, the per-character id, the save stamp and the last-played byte. After that, the **existing**
`DsrSaveWriter` writes the master over it as if it were a throwaway character.

I ran this here on a copy:

1. I cloned HAVAL (11 s) into slot 6.
2. I migrated DS3 MWP into slot 6 with `--last-played`.

The writer accepted the slot, and `dsc` passed 13 of 13 self-checks. Last-played was a no-op that validated. Everything
after the file (whether the game loads it) is an in-game check.

## Evidence ledger

### E1. Container and empty slots

| # | Claim | Label | Evidence |
|---|---|---|---|
| 1.1 | An empty slot's entry is the length prefix `0x60000`, then 0x60000 zero bytes, then the 12 bytes of 0x0C padding. Its MD5 is valid | observed | `DRAKS0005.sl2` entries 5-9 (slots 6-10): 0 non-zero data bytes. Script `scratchpad/prov/a1.py` |
| 1.2 | Every entry keeps a fixed size (0x60030) and offset. Filling an empty slot moves nothing in the BND4 header | observed + source | save-dsr.md (3 sources). The clone experiment changed only `USER_DATA005` and `USER_DATA010`, and the independent BND4 walk in `dsc` passed |
| 1.3 | The game picks a new IV for each entry it writes. The IV is not tied to the slot. Re-encrypting with the destination entry's existing IV is fine | observed (pattern) / inferred (meaning) | The IVs cluster by write batch. Entries 5-9 share the byte pattern `f937....b4c2....9f1f....2a91....`, which looks like one batch at file creation. Entry 4 (HAVAL) and entry 10 share the pattern `ed50....8534....cadd....8c99....`, which looks like the last save. The writer already reuses the stored IV (write-dsr.md, "Container") |
| 1.4 | DSR saves carry **no account identity** | observed + source | The Steam32 id of Michael's folder (12345678) does not occur in any of the 11 decrypted entries, as a u32, as a u64 SteamID64 or as UTF-16 text (`a2.py`). DSRSave `ds3/lib/slotTransfer.ts` says of DS1: "a save carries no account identity at all", in contrast to DS3, which must be rebound to the SteamID. A Nexus Mods DSR "mule" save (`darksoulsremastered/mods/10`) is distributed as a drop-in `DRAKS0005.sl2` |
| 1.5 | No inner checksum covers an entry, so a cloned entry needs only the outer MD5 | inferred | write-dsr.md, "No inner checksum" (4 arguments). DSRSave's slot copy recomputes only the outer MD5 (source) |

### E2. Per-slot data outside the entry (USER_DATA010)

| # | Field (offsets in this repo's frame: plaintext including the length prefix) | Label | Evidence |
|---|---|---|---|
| 2.1 | Occupied flags: `+0xB4 + (slot-1)`, u8, 1 = used | observed + 3 sources | Michael's file `01 01 01 01 01 00 00 00 00 00`. The sample has a stale record for deleted slots, and the reader correctly ignores it (save-dsr.md) |
| 2.2 | Load-menu record: 400 bytes at `+0xC4 + 400*(slot-1)` | observed | These fields line up on all 5 records of Michael's file and on the sample: name +0, SL +36, play time s +40, souls earned +44, map id +0x30 (`00 00 01 12` = m18_01, as in the entry header +0x08), appearance floats and face bytes from about +0x60, the equipment preview ids from about +0x150 (Fists 900000, the hilt 212000 and others), and a per-character u32 at **+0x188** (E3.1) |
| 2.3 | A never-used slot's record holds a default pattern: name and SL zero, `ffffffff` at +0x30 and +0x50, neutral appearance floats, 0x80 face bytes, `ffffffff` equipment preview | observed | Records 6-10 of Michael's file |
| 2.4 | Deleting a character clears only the occupied flag and the name. The rest of the record stays stale and is ignored | observed | Sample records 2-7: SL 20/60/102/40/0/40 are left, while only slot 1 is occupied |
| 2.5 | `+0x49` (u8) is the last-played candidate. It reads slot 5 (index 4) on Michael's file | observed / meaning unconfirmed | write-dsr.md, "Last-played slot" |
| 2.6 | DSRSave's load-screen block is **0x14 bytes off** the record. `LOAD_SCREEN_BASE` 0xC0 in its frame (+0x10) is our `+0xB0`, but the record starts at `+0xC4`. So `copyCharacterSlot` copies `[rec-0x14, rec+0x17C)`. It skips the record's last 0x14 bytes, which include the +0x188 id, and it overwrites the previous record's tail. It snapshots and restores the occupied flags because its slot-0 block covers them | source (code) + observed (byte layout) / consequence inferred | `ds1/lib/slotDuplicator.ts` (`LOAD_SCREEN_BASE = 0xC0`, `OCCUPIED_FLAG_BASE = 0xC4`, and the comment "These ten bytes sit inside slot 0's load screen block"). The same +0x10 frame applies to all 11 entries in its `SaveFileEditor.ts` (one loop over `BASE_SLOT_OFFSET + i*SAVE_SLOT_SIZE`, name at 0x108 = our 0xF8). **Do not copy that window: use the aligned record** |
| 2.7 | "The load screen entry is cosmetic and the game rewrites it" | source (unverified) | DSRSave `importSlotFromBinary`, which sets only the occupied flag. Not relied on here: the provisioner copies the record anyway, and `DsrSaveWriter` refuses a slot whose record does not hold the character's name, SL and souls earned |

### E3. Fields inside the entry that relate to other slots

I searched every byte offset for a value equal to the slot index (0-based or 1-based) in all 5 used slots (`a2.py`).

| # | Claim | Label | Evidence |
|---|---|---|---|
| 3.1 | Entry `+0x16C` (u32) equals the slot number 1..5 on Michael's file and equals menu record +0x188. It is **not** the slot index | observed | The sample's slot 1 holds 57 (0x39) in both places. Sample stale records with the same name share the value ("Ferro" 0x37/0x37, "da" 0x38/0x38). Michael's creation order equals his slot order (stamps 2023-06 ... 2026-10), so this is most likely a per-file **character serial / creation counter** (inferred). No "next value" counter was found in USER_DATA010's header (unknown where the game keeps it) |
| 3.2 | No other byte of the entry depends on the slot index | observed (5 slots, one file) | Only +0x16C was found by the search |
| 3.3 | Entry `+0x1A0` is a u64 FILETIME of the last save, followed by `1.03.1` | observed | write-dsr.md. A clone carries the source's stamp |
| 3.4 | A u16 at (deaths + 8) is mirrored at (section J + 0x36) inside the same entry | observed (6 slots) | `a8.py`: e274/e274, e0a9/e0a9 and so on. It is internal, so a whole-entry clone keeps it consistent |

### E4. What one entry holds: everything travels with a clone

| # | Claim | Label | Evidence |
|---|---|---|---|
| 4.1 | DSR has **no separate world/progress entry**. Event flags (bosses, bonfires lit/kindled and warp bits, NPC quest states, doors, picked-up items), deaths, NG+, gestures, position and map, per-map object state, appearance and inventory are all inside `USER_DATA00(n-1)` | observed + source | There are 11 entries: 10 characters and the menu. The flag region is at deaths + 0x11 inside the entry (save-dsr.md). DSRSave reads bonfires, NG+ and gestures relative to pattern1 inside the entry (`ds1/lib/Character.ts`) |
| 4.2 | Entry header `+0x04..+0x5C`: `0x47`, map id (+0x08), play time ms (+0x0C), then a section table of (offset, size) pairs. Its sections chain: (0x5C, A), (0x5C, B), ..., (F = world/flags, size **0x16D01 on every slot**), (G, variable), (H, variable), (I, 0x20004), (J, 0x2C) | observed (6 characters) | HAVAL: A ends at 0x1F1BD = F, F + 0x16D01 = 0x35EBE = G, G + 0x60 = 0x35F1E = H, I = 0x35F6E, I + 0x20004 = 0x55F72 = J (`a6.py`). G is 0x60 on HAVAL/Achilles, 0xA1 on Plato, 0xC3 on MIKEBTC and 0x118 on the sample. B's end also varies (0x1E480..0x1E510). So **section offsets move with progress**, and any edit that changes a size must rewrite the table (inferred) |
| 4.3 | The player's position is 3 floats at H + 4, with the facing angle at H + 0x18 | observed (values plausible) / meaning inferred, no source | HAVAL m18_01 (-13.66, 184.74, -45.82). Achilles m18_01 (1.65, 196.07, 2.75). Plato m10_01 (61.0, 17.2, -116.8). The sample m10_02 (-48.9, -60.1, 54.6). The only position difference between HAVAL and Achilles is at this spot (`a7.py`) |
| 4.4 | A brand-new character already has about **202 event flags set** (the game's default world state). "New game" therefore means a fresh template's flags, **not zeroed flags** | observed | Set-flag totals (`b3.py`): HAVAL 202, Achilles 205, sample 518, Plato 697/618, MIKEBTC 895 |

### E5. What a fresh slot looks like (part b)

| Slot | Play | State | Label |
|---|---|---|---|
| HAVAL, slot 5 | 11.8 s (header 0x2E30 ms) | Warrior, male, SL 4, souls 0, deaths 0, m18_01 Undead Asylum, still **in the cell**. Inventory: Master Key (gift), Straight Sword Hilt, Black Separation Crystal, Darksign, the Warrior armour (worn), Fists and bare placeholders. No Dungeon Cell Key. 202 flags. The tail after J (about 0x55FBE..) is zero | observed |
| Achilles, slot 2 | 95.8 s | Same class and same section sizes as HAVAL. In 85 s more he picked up the **Dungeon Cell Key**, gained 60 souls, set 3 flags (11810103, 51810000, 61810103; decoded with the DsrEventFlags addressing; meaning inferred: cell door and key pickup) and moved. About 20 KB of the tail region after J now holds per-map entity records (indices, `04 00 00 00 01`, then ids) | observed (bytes) / inferred (meaning) |
| DSRSave sample (third party) | 17:43 | Warrior, female, Firelink after the Asylum Demon, 518 flags | observed |

HAVAL is the cleanest template available: game-written, at the very start of the game, with nothing picked up. Achilles is
a usable second choice. HAVAL and Achilles have byte-identical section tables, which shows that a fresh slot has a fixed
shape (observed on two slots, inferred in general).

### E6. The clone experiment (observed, on copies)

Script: `/tmp/claude-0/-home-user/3b695775-6537-5cd8-ad94-c51c0c1285bd/scratchpad/prov/clone.py`, Python with its own
BND4/AES/MD5 code and no repo code. The build and outputs are in `/tmp/work-provdsr/scratch/provision/`.

1. **`haval-to-6.sl2`** ("full" clone) was made in these steps:
   - It copies HAVAL's plaintext into entry 5, re-encrypted with entry 5's own IV and a new MD5.
   - It copies record 5 to record 6 (aligned at +0xC4).
   - It sets occupied[5] = 1.
   - It sets the serial to max + 1 = 6, in both the entry (+0x16C) and the record (+0x188).
   - It sets the stamp to the newest + 1 s.
   - It sets `+0x49` = 5.

   **Result:** `dsc show` reads slot 6 as HAVAL (Warrior, SL 4, 0:00:11, the same inventory and loadout), and the container
   check passes.
2. **`dsc migrate DS30000.sl2 --slot 1 --to haval-to-6.sl2 --target-slot 6 --last-played`**

   **Result:** exit 0.
   - The writer's checks pass.
   - Its last-played check says "slot 6 already has the newest save timestamp and USER_DATA010 +0x49 = 5; nothing to write".
   - `dsc` passes 13 of 13 checks: only `USER_DATA005` and `USER_DATA010` changed, the slot re-reads as MWP SL 14 with 18
     items, and the other 5 characters are unchanged.
3. **The "plain" clone** (HAVAL copied, record and flag only; no serial, stamp or `+0x49` change).

   **Result:** with `--last-played` it is **refused** ("+0x49 reads 4, but the slot saved last is slot 5"): two slots then
   carry the same newest stamp. Without `--last-played` it writes, and 13 checks pass. A plain clone of MIKEBTC into slot
   6 also writes.

**Why last-played validates.** When the new slot is the first empty slot after the last occupied one (no gaps), all three
readings of `+0x49` that write-dsr.md could not tell apart agree:

- the slot saved last (newest stamp);
- the highest occupied slot;
- the number of characters - 1.

So setting `+0x49` there is a guess no worse than the game's own pattern (inferred). On Michael's file that slot is 6.

### E7. Open-source tools read

| Tool | What it does for "create/copy" | Takeaway |
|---|---|---|
| Piroshkiv/DSRSave @ 69f926a, `ds1/lib/slotDuplicator.ts` (Apache-2.0) | `copyCharacterSlot`: copies the raw slot entry, copies the 400-byte load-screen block (0x14 off, E2.6) and sets the occupied flag. `importSlotFromBinary` (`.bin.dsrslot`): copies the entry and sets only the flag. It changes no id or stamp | Confirms the method: a whole-entry copy plus the menu flag. Its window bug is a reason to implement our own copy |
| Same, `ds1/lib/saveEmbedder.ts` + `FixSavePage.tsx` ("Fix save") | It ships a real `DRAKS0005.sl2` (its author's Warrior "0" at Firelink) as `public/DRAKS0005.sl2`. It copies that slot 0 into the user's slot, then restores the user's bytes `0x00..0x1E470` (its frame), that is our `[0, 0x1E460)`: header, stats, inventory and appearance | **Precedent for bundling a game-written template.** But the graft keeps the user's section table (E4.2) above the template's world bytes, which come from 0x1E460 on. Whenever the B/G/H sizes differ, the table no longer matches the bytes (inferred). Not a safe "reset progress" method |
| Same, `ds3/lib/slotTransfer.ts` | DS3: the entry, the summary block, the active flag and the **SteamID rebind** | Contrast: DSR needs no rebind (E1.4) |
| Same, `Character.ts` | The class byte setter (0x12E there, our +0x11E), the appearance offsets (hair colour, face block at 0xE414.., 130-byte `.dsrchr` presets from BobDoleOwndU's DSAppearancePresetTool) and the bonfire warp bits relative to pattern1 | Ways to adjust a template's class and face later (source; unverified here) |
| darthdemono/sl2-analyzer, alfizari editor, souls_givifier, SL2Bonfire (versions in save-dsr.md) | Read and edit only. No slot creation | none |
| Nexus Mods `darksoulsremastered/mods/10` | A whole DSR mule save (10 characters) shared for drop-in use. The author warns of bans online | Community precedent: DSR save files are portable between accounts and are shared |

## (a) Slot copy: what must change, what comes along, what can be reset

**Must change** (all observed in E6 to give a file that `DsrSaveReader` and `DsrSaveWriter` accept):

1. Entry `USER_DATA00(d-1)`: the source plaintext (0x60004 bytes with the prefix, plus its padding), re-encrypted with that
   entry's IV, then `MD5(IV + ciphertext)`.
2. `USER_DATA010 +0xB4 + (d-1)` = 1.
3. The menu record `+0xC4 + 400*(d-1)` = the source's record, all 400 bytes, aligned.
4. The serial, entry `+0x16C` and record `+0x188`: set to max over the occupied slots + 1. This follows the observed game
   pattern, in which no two live slots share it (inferred). Leaving the duplicate is an alternative (unknown effect).
5. The stamp, entry `+0x1A0`: newer than every other slot, so that it is unique. Use the current time, or the newest + 1 s.
6. `+0x49` = d - 1, but only when d is the first empty slot after the highest occupied one (E6). Otherwise leave it alone
   and let the writer refuse `MakeLastPlayed`, as it does today.

**Comes along** with the source entry: the entire world and history (E4.1): bosses, bonfires and their warp bits, NPC quest
lines, opened doors and shortcuts, picked-up items, position and map, NG+ cycle, deaths, play time, humanity, covenant,
class byte, gender and face, gestures, the Bottomless Box (not located), and the inventory and equipment. The writer then
replaces only name, stats, SL, souls, held items and equipment (write-dsr.md, "Not written").

**Can it be reset? Not safely, from an advanced slot.**

- The flag region (F) has a fixed size. It could be overwritten with a fresh template's F. But 202 of its flags are default
  state (E4.4), the meaning of most bits is unknown, and the key items that progress gave stay in the inventory (for example
  the Lordvessel without its flags).
- G/H (position and a variable list), B's variable tail and the per-map state after J change size. Changing them means
  rewriting the section table.

DSRSave's "Fix save" graft shows the trap (E7). The safe direction is the reverse: **start from a fresh slot and write the
character into it** with the fixed-size fields the writer already handles.

## (b) A fresh template

HAVAL (E5) is a game-written "new game" slot: in the Asylum cell, before the Dungeon Cell Key, deaths 0, 202 default flags.
As a template it gives exactly "start DSR from the beginning with the shared character".

**Can be set safely**, because the writer already does it, with its checks: name, stats/SL (on the template's class row),
souls, inventory, equipment, and the menu record fields name/SL/souls earned.

**Template-bound** (stay as in the template; the game's own fields):

| Field | Note | Status |
|---|---|---|
| Class byte (Warrior) | The Migrator plans stats on "the target class from the save" (migration.md 4), so this works as is. Setting it to the DS3 master's same-named class is possible (DSRSave has a setter), but the Asylum's class-weapon pickup and the SL formula depend on it | inferred; needs in-game check |
| Gender, face, hair | HAVAL's male face, chosen by Michael. Presets could be applied (DSRSave offsets) | source; untested |
| Play time 11 s, deaths 0, NG+ 0 | Correct for a new DSR run. The launcher's history is per game anyway | observed |
| Gift (Master Key), Darksign, Estus later | The Master Key is game-bound and kept. Darksign and Black Separation Crystal are shared items and go to `Displaced`. The template's armour and hilt go to `Displaced` on the first write (Core rule) | observed in the migrate run |
| The menu record's equipment preview and appearance | They show the template's gear on the load screen until the game rewrites the record on its first save | inferred (DSRSave claim) |
| The stamp version `1.03.1` | A template from another game version could be stale. Validate it on use | observed / inferred |

**Not resettable** (from E4.2): world sections whose size changes. Never edit them. Always take the whole fresh entry.

**Template validation the provisioner should require** (so that it never clones a played slot by mistake):

- it reads with `DsrSaveReader` with no new warning;
- play time under 5 min, map m18_01, deaths 0, NG+ 0;
- no Dungeon Cell Key (HAVAL) or at most the Asylum keys (Achilles);
- the section table chains (A end = F, F + 0x16D01 = G, and so on);
- the version is `1.03.1`;
- `+0x16C` equals record `+0x188`;
- the inventory passes the writer's input rules.

## (c) Where the template comes from: legal and practical

| Option | Practical | Legal/ToS (not legal advice) | Verdict |
|---|---|---|---|
| **1. Capture from the player's own DSR save**: the launcher finds a fresh slot (E5 rules), copies its entry + record once to `%LOCALAPPDATA%\DSCollection\templates\dsr-fresh.bin` and reuses it | Works today for Michael (HAVAL; Achilles as backup). Needs no repo change to the save rule. Version-correct by construction. Fails for a user with no fresh slot | Nothing is redistributed. It is the player's own game-written data | **Recommended source** |
| 2. Bundle a template with the launcher (HAVAL's entry + record, about 384 KB) | Portable: DSR has no account binding (E1.4). Deterministic. Works on a fresh install that already has a `DRAKS0005.sl2` | It is save data generated by the game, not FromSoftware art, code or params. The bundled bytes still reflect game state (ids, flags). Precedents: DSRSave ships a real `DRAKS0005.sl2` under Apache-2.0, and Nexus Mods hosts DSR save files. **Conflict with this repo's own rule**: "Save files are gitignored and never committed" (README, "Honesty rules"). Bundling needs Michael's explicit OK | Optional fallback, only with Michael's OK |
| 3. Automate "New Game" with the auto-boot DLL (`native/AutoBoot`, not this thread's) | Long, version-sensitive menu flow: New Game, class, gift, gender and face, the name keyboard, confirm, the intro, then a save and quit. The DLL today only presses Continue and stops when the player exists (autoboot.md). It needs a timed quit-to-title and offline launch. Each step is unknown | No issue | Not recommended (fragile; gives the same bytes as option 1) |
| 4. Clone any existing (played) slot | Simple. But it brings that character's whole world (a) | No issue | Only as an explicit "copy this character's progress" feature, never for provisioning |

**If the player has no DSR save file at all:** the launcher needs one that the game wrote. Whether DSR writes
`DRAKS0005.sl2` at the title screen before a character exists is **unknown**. Ask Michael to start DSR once to the title, or
use option 2 with a whole-file template (also needs his OK).

## Recommendation for "one DS3 character, launcher-managed DSR copy"

**Fresh-template provisioning, then the normal write.**

1. Before the first DSR launch of a master that has no DSR link, the launcher provisions:
   - **slot**: the first empty slot after the highest occupied one (Michael: 6). If there is none, the first empty slot,
     without last-played. If all 10 are full, refuse.
   - **template**: the captured template (option 1). Refuse with a clear message when no valid template exists.
   - **edits**: the six listed in (a): entry, flag, record, serial, stamp, `+0x49`.
   - **output**: a new file, then the same checks and atomic replace as `SaveWriteStep`.
2. The new slot is then linked like a chosen throwaway slot. `Migrator.Plan` with the slot's class, then `DsrSaveWriter`,
   unchanged. Both were observed to accept the provisioned slot (E6).
3. Michael never picks or creates a DSR slot. The DS3 character is the master. Read-back and sync are as today.

**Required changes** (to be made by their owners; this thread changed no code):

- **Core** (`Core/Games/Dsr`): a `DsrSlotProvisioner`. It takes a read-only input save and a template, and writes a new
  output, with checks in the writer's style:
  - only the destination entry and `USER_DATA010` change;
  - the template plaintext lands byte-exact except the serial and the stamp;
  - occupied flag set, record aligned, `+0x49` set;
  - the other slots are byte-identical;
  - a re-read with `DsrSaveReader` gives the template character.

  Also a `DsrSlotTemplate` (capture + validation, E5 rules), and an `ISlotProvisioner` per game so that DS2 can follow.
- **Launcher.Model** (`SaveWriteStep`, step 2.2): today "with a master that is not in this game yet, it aborts and asks for
  a slot to write over". It should provision instead, and record `provisioned = true` and the template id in
  `sync-dsr.json`.
- **Godot** (`src/DSCollection.Launcher`, not buildable here): hide the DSR slot picker for a provisioned or linked game.
  There are no other call-site edits, because the step runs inside `LaunchAsync` (launcher-save-sync.md 6).

**Online rule.** Every provisioned slot is launcher-written by definition. The launcher must start DSR only offline or on
Seamless Co-op:

- **launch guard**: refuse a DSR launch whose save holds a launcher-written slot unless `AutoBootSettings.OfflineConfirmed`
  is set or the Seamless path is used;
- **why it matters**: write-dsr.md item 9 and the Nexus author's warning say edited characters are a ban risk;
- **reach of a ban** (inferred): a flag may apply to the account, not one slot, so the other characters in the same file are
  covered by the same rule.

**Risks, ranked:**

1. **The game might not load a cloned slot.** Inferred low: DSRSave's copy and the Nexus mule saves are in use, and no
   inner checksum exists. Unknown here.
2. **Last-played** reading of `+0x49`: safe only in the "next after the last" case (E6).
3. **Serial `+0x16C`/`+0x188`**: meaning unknown. Max + 1 copies the game's own pattern.
4. **Template class and face**: Warrior and HAVAL's face, unless changed (untested).
5. **No fresh slot** on a new install: option 2 needs Michael's OK.
6. **A template from another game version.** Guarded by the version check.
7. **A cloud copy** (OneDrive Documents, Steam Cloud) restoring the old file: the same open item as launcher-save-sync.md 8.4.

## Needs in-game check (ordered)

1. Copy `/tmp/work-provdsr/scratch/provision/ds3-1-into-dsr6.sl2` (or regenerate it) over a backup of the save, offline.
   The load menu must show 6 characters. Slot 6 must be MWP, SL 14.
2. Continue loads slot 6 (`+0x49` = 5, newest stamp).
3. Slot 6 spawns in the Asylum cell with the written gear. Rest, quit, reload. Then check that the game rewrote the menu
   record (preview gear) and the stamp, and what it did with `+0x16C`/`+0x188`.
4. The other 5 characters still load (the serial and the stamp of slot 5 are unchanged).
5. Optional: a clone with the serial left duplicated (plain) also loads, which tells whether the serial matters.

## Sources

- **This repo:**
  - `docs/research/save-dsr.md` and `write-dsr.md` (layout, writer rules, last-played readings);
  - `docs/research/launcher-save-sync.md` (`SaveWriteStep` step 2.2);
  - `docs/research/autoboot.md`, `docs/migration.md` 3-4, `README.md` ("Honesty rules");
  - `src/DSCollection.Core/Launch/AutoBootSettings.cs` (`OfflineConfirmed`; read only).
- **Piroshkiv/DSRSave** @ 69f926a (Apache-2.0), read in `/tmp/dsrw-src/DSRSave`, `ds1-save-editor/src/apps/`:
  - `ds1/lib/slotDuplicator.ts`, `ds1/lib/saveEmbedder.ts`, `ds1/components/FixSavePage.tsx`;
  - `ds1/lib/Character.ts`, `ds1/lib/SaveFileEditor.ts`, `ds1/lib/i18n.ts` (Fix-save texts);
  - `ds3/lib/slotTransfer.ts`;
  - `public/DRAKS0005.sl2` (the sample, read from `/tmp/work-dsrv/extra/DSRSave-sample.sl2`).
- **Nexus Mods**, DSR mule save: https://www.nexusmods.com/darksoulsremastered/mods/10 (fetched 2026-10-30: a drop-in
  `DRAKS0005.sl2`, with a ban warning).
- **Steam DSR discussion** on backing up `DRAKS0005.sl2`:
  https://steamcommunity.com/app/570940/discussions/0/1697174779866193654 (no slot-transfer facts).
- **Analysis scripts** (this thread, scratch only; Python `-I`, input copies only):
  `/tmp/claude-0/-home-user/3b695775-6537-5cd8-ad94-c51c0c1285bd/scratchpad/prov/`, files `dsr.py`, `a1.py` to `a9.py`,
  `b1.py` to `b3.py` and `clone.py`.
- **Experiment outputs:** `/tmp/work-provdsr/scratch/provision/`: `haval-to-6.sl2`, `ds3-1-into-dsr6.sl2`, `migrate.txt`,
  `plain.txt`, `plain2.txt`, `mk.txt`.
