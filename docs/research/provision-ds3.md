# Provisioning a DS3 character into an empty slot (research, evidence ledger)

Date: 2026-10-30. Thread: provision-ds3 (research only). No source file was changed. This page is the only file this thread
writes. Michael's saves were read from copies (`/tmp/work-provds3/in`, read-only) and never written. SHA-256 before and
after: DS30000 `0eb0694d`, BonfireCollection `87828fcd`, DRAKS0005 `48b28c5c`, DS2SOFS0000 `8a8ad45d`.

**The question.** Michael decided on 2026-10-30 that there is **one** character. It is created in DS3 (the home game), and
the launcher keeps DSR and DS2 copies of it behind the scenes. Today every writer refuses an empty slot (write-ds3.md,
"Refusals": "free slot (creating characters is not supported)"). This page answers, for Dark Souls III: how can a save
writer create a character in an empty slot so that it loads in the game? It also answers what DS3's role as the home game
means for provisioning. The DSR and DS2 answers are in [`provision-dsr.md`](provision-dsr.md) and
[`provision-ds2.md`](provision-ds2.md).

Labels:

- **observed**: seen here, in bytes of the copies or in runs on them.
- **source**: read in another tool's code or docs. The tool and commit are named.
- **inferred**: my reasoning from those facts.
- **unknown**: not settled.

Nobody can run DS3 here, so every claim about how the game *reacts* is inferred or unknown. Those claims are listed under
"Needs in-game check".

## Short answer

1. **In the normal flow DS3 never needs provisioning.** Michael creates the character in DS3 himself, in the game's own
   menu. The launcher only has to *adopt* that slot as the master. The DSR and DS2 copies are the ones that get provisioned.
   One gap: today the master is adopted from whichever game is launched first (`SaveWriteStep`, first launch, no master).
   If DSR or DS2 is launched first, that game's selected slot becomes the master. That breaks the decision (E8).
2. **When a DS3 slot has to be created** (a restore after a lost save, a new PC, another Steam account), it is a **copy of
   one whole slot entry plus four edits**:
   - the entry `USER_DATA00N`, re-encrypted with that entry's own IV;
   - its 554-byte load-screen entry in `USER_DATA010`;
   - the in-use byte;
   - the **SteamID64** stored in the slot. It must equal the save's own ID at `USER_DATA010 +0x8`.

   No field in a DS3 slot holds its slot index (observed, 7 slots). There is no inner checksum that tools recompute
   (source). The one unknown is the u32 at slot header +0x24.
3. **Observed here, on copies.** Three clones went into empty slot 3 of `DS30000.sl2`: Michael's slot 2 "MP" (3:40), with
   and without its load-screen entry, and er-save-manager's fresh fixture, with its SteamID rebound. All three read back
   with `dsc show`. The **existing** `Ds3SaveWriter` then wrote DSR "HAVAL" and DS2 "MIKE" into the cloned slot with
   `--last-played`, and `dsc` passed 13 of 13 checks each time. Whether the game loads such a slot is an in-game check.
4. **What comes along is the source's whole world.** DS3 has no separate world entry. A reset means "start from a young
   slot", not "zero the flags": a fresh slot already has about 122 flags set.
5. **Never bundle a whole DS3 save.** `USER_DATA011` is a DCX-compressed BND4 of **103 game params**, the regulation
   (observed), so it is FromSoftware data. A slot entry alone has no FromSoftware assets, but it does hold Michael's
   SteamID, name and face. For DS3 there is nothing to bundle anyway, because the template is the player's own character.
6. **New blocker found (observed).** A DS3 slot that holds the **Seamless Co-op goods** 589000-589005 (er-save-manager's
   fixture holds them) is imported fine. But writing it back, even into the same slot, is **refused** by `Ds3SaveWriter`
   ("not a DS3 goods/spell row"). Once Michael plays DS3 under Seamless Co-op, every launcher write to his DS3 slot would
   abort (E9).

## Evidence ledger

### E1. Container and empty slots

| # | Claim | Label | Evidence |
|---|---|---|---|
| 1.1 | `DS30000.sl2` is a BND4 with 12 entries. `USER_DATA000-009` are slots (0xC0030 bytes each), `USER_DATA010` is the menu entry (0x60030) and `USER_DATA011` is 0x100040 bytes. Every MD5 is valid | observed | `prov3/a1.py` on both files |
| 1.2 | An empty slot is the length prefix 0xC0000, then 0xC0000 zero bytes, then the 12 bytes of 0x0C padding (13 non-zero bytes in all) | observed | Entries 3-9 in both files. er-save-manager `DS3Slot.is_empty` tests `data[4:12] == 0` (source) |
| 1.3 | The empty entries' IVs share one byte pattern (`2d62....5812....`) with `USER_DATA011`. They were written once, at file creation, and are identical in both files. Re-encrypting with the destination entry's own IV is what the writer already does | observed (pattern) / inferred (meaning) | `a1.py`. write-ds3.md, "Container" |
| 1.4 | Filling an empty slot moves nothing: every entry keeps its size and offset, and the BND4 header is untouched | observed | Clone outputs: only `USER_DATA003` and `USER_DATA010` differ (`clone.py` check, and `dsc`'s independent BND4 walk in E6) |
| 1.5 | **`USER_DATA011` is the regulation:** a DCX (`DFLT`) zlib stream. Inflated, it is 13,445,834 bytes of BND4 with 103 files named `\...\ActionButtonParam.param`, `AtkParam_Pc.param`, `BonfireWarpParam.param`, and so on. It is byte-identical in both of Michael's files | observed | `prov3/b2.py`, `b3.py` |

### E2. Account binding (the DS3-specific part)

| # | Claim | Label | Evidence |
|---|---|---|---|
| 2.1 | `USER_DATA010 +0x8` holds the SteamID64 of the save's account. For Michael it is `0x0110000100BC614E`: Steam32 12345678, the same account id as his DSR folder | observed | `a2.py`. provision-dsr.md E1.4 (12345678) |
| 2.2 | **Every occupied slot holds the same SteamID64 at `u32[slot+0x58] + 0x6F`**, which is 0x6F bytes into the last directory section (size 0x5B). That is the only place in each slot where it occurs, as u32 or u64 | observed (6 slots, 2 files) + source | `a2.py`: slot 0 at 0x77478, slot 1 at 0x735A7, slot 2 at 0x77808, and so on. er-save-manager `games/ds3_steamid.py` and `DS3/character_ops.py` (`_patch_slot_steamid`, ptr@0x58 + 0x6F) @ d1731fd. DSRSave `ds3/lib/constants.ts` (`STEAMID_SLOT_PTR_OFFSET = 0x58`, `STEAMID_PTR_TO_ID = 0x6F`) @ 69f926a |
| 2.3 | "the game refuses a character whose ID isn't the running account's" | source (not verified here) | DSRSave `ds3/lib/slotTransfer.ts`, header comment. er-save-manager rebinds on every transfer and import (`transfer_slot`, `place_character`). alfizari's import keeps the destination's ID ("Steam ID preserved", `main_ds3.py` `import_save_from_data`) |
| 2.4 | er-save-manager's fixture is "sanitized": its slot ID is `0x0110000100000000` (Steam32 = 0, prefix kept). A bundled or shared slot must therefore be rebound when it is provisioned | observed | `a3.py` on `DS3_slot0_sanitized.bin` |
| 2.5 | The save folder name is the same ID in hex (`DarkSoulsIII\0110000100bc614e\`) | source | DSRSave `ds3/lib/steamId.ts` (`steamIdFromPath`) |

### E3. Per-slot data outside the entry (USER_DATA010)

| # | Field (offsets count from the plaintext's first byte, prefix included) | Label | Evidence |
|---|---|---|---|
| 3.1 | In-use bytes `+0x1098 + slot` (1 = listed). Michael's files read `01 01 01 00 ...` | observed + 3 sources | save-ds3.md. er-save-manager `save.py`, DSRSave `SLOT_ACTIVE_FLAGS_OFFSET` |
| 3.2 | Load-screen entry `+0x10A2 + 0x22A*slot`, 554 bytes: name +0x00, SL +0x22, seconds +0x26, soul memory +0x2A, FACE copy +0x3A (0xF4), arm style +0x136, typed equip ids +0x152, equip ids +0x1AA, body/class/mirror +0x21E..0x220 | observed (fields) + source (layout) | save-ds3.md. er-save-manager `character_ops.py` (`DIR_*`). On the clone of slot 2, the copied entry's FACE block equals the slot's FACE block (`b7.py`) |
| 3.3 | The 7 never-used entries of Michael's file are identical to each other. They equal er-save-manager's `_DIR_EMPTY_TEMPLATE` except bytes +0x130..+0x133 | observed | `b1.py` |
| 3.4 | `+0xFE8`, i32: the last-loaded slot (2 in DS30000, 0 in BonfireCollection) | consistent, single source | write-ds3.md. The provisioner leaves it alone; `MakeLastPlayed` sets it (E6) |
| 3.5 | **`USER_DATA010` after the 10 entries (from +0x2646) holds stale slot bytes.** In `DS30000.sl2`, 22,292 of its 22,521 non-zero bytes in 0x2646-0x10000, and all 23,311 non-zero bytes above that, equal **slot 2** (the last-loaded slot) at the same offsets. In BonfireCollection the region matches no current slot | observed / inferred: a reused serialisation buffer the game does not read | `a5.py`, `a6.py`. Same pattern as the stale tail after a slot's last section (write-ds3.md, "Growth"). The provisioner must leave it alone. The writer already does |
| 3.6 | Load-screen entry tail +0x221..+0x229: slot 0 `..21..`, slot 1 `01 22`, slot 2 all zero, empty slots zero | observed / unknown meaning | `b1.py`. Copied along with the entry |

### E4. Fields inside the slot that relate to the slot index or to other slots

| # | Claim | Label | Evidence |
|---|---|---|---|
| 4.1 | **No byte in a DS3 slot holds its slot index.** I searched u8 and u32 values equal to the index (0-based and 1-based) on all 7 real slots at once (Michael's 6 and the fixture as slot 0), relative to three anchors: the slot start (0-0x10000), the gaitem end G (0-0x20000) and the event-flag section (flags, sections 0x40-0x58 and the tail). I also searched the header and sections 0x28, 0x30, 0x40, 0x48, 0x58 and the 0x200 bytes before the flags. There were 0 hits | observed | `a7.py`, `a8.py` |
| 4.2 | Slot header **+0x24** (the "0x20 pair", `(0x5C, u32)`) is different in each slot and changes on every game save. It does not occur anywhere else in the file: not in `USER_DATA010` and not in other slots. It is not CRC32 (or its inverse), Adler-32, MD5, SHA-1 or SHA-256 (first or last u32), a u32 sum or a byte sum, over 40 ranges with and without the field zeroed | observed / **unknown** meaning | `a9.py`. write-ds3.md "Needs in-game check" 2. A whole-slot clone carries the source's value unchanged, so it stays consistent with the slot bytes *if* it depends only on them. Two slots then share one value: the effect is unknown (compare DSR's serial, provision-dsr.md E3.1) |
| 4.3 | Last section +0x0A, u32: 4002951 (slot 0, fixture), 4002950 (slot 2), 3002955 (MWP at High Wall), 5302950 and 4702900 (Bonfire Collection mod maps 53 and 47) | observed / inferred: the respawn (last bonfire) entity id | `b4.py`. The values follow the map byte at header +0x0B |
| 4.4 | Position: section 0x48 +4 holds 3 floats, then 1.0, then the facing angle (slot 2: 270.0, -56.3, 605.8). Section 0x28 holds a region id (400101/400102/300003/530000/470000) and a second xyz, which is zero on both young slots | observed (values) / inferred (meaning, no source) | `b5.py` |

### E5. What a slot holds: everything travels with a clone

| # | Claim | Label | Evidence |
|---|---|---|---|
| 5.1 | DS3 has **no separate world/progress entry**. Event flags (bosses, bonfires lit, warps, NPC quest states, item pickups; section 0x38, 0x33E01 bytes), the per-map enemy/NPC death state (section 0x40, "CHR"), position, respawn, NG+ (section 0x30), gestures, visited regions, the storage box, appearance, class, soul memory, play time, the death candidate and the SteamID are all inside `USER_DATA00N` | observed + source | save-ds3.md. er-save-manager `DS3/slot.py` docstring (sections, CHR death bits: "reviving needs the bit cleared as well as the flags") |
| 5.2 | A fresh character already has **about 122 event flags set**: the fixture at 46 s has 86 in block 0 and 15 in block 18, among them the Cemetery of Ash bonfire 14000001. "New game" is therefore a fresh slot's flags, **not zeroed flags** | observed | `b4.py`, `b6.py` |
| 5.3 | Sections whose size changes with progress: 0x10/0x18 (gaitem growth), 0x40 (CHR: 0xA1 on young slots, 0xE11 on slot 0, 0x19C on MWP). Every later section moves, and the directory is the only record of the offsets | observed + source | `a2.py` directory dumps. er-save-manager `slot.py` ("any change in data size must grow the sections containing it and shift every section after it") |
| 5.4 | Tools can reset parts of the world: er-save-manager has Boss Revival, NPC Revival (flags + CHR bit), bonfire light/unlight, quest steps and NG+ edits | source | er-save-manager README "DS3" and `docs/user-guide/dark-souls-3.md` "World State". Not used here |

### E6. The clone experiments (observed, on copies)

Script: `prov3/clone.py` (Python with its own BND4/AES/MD5 code; no repo code). Outputs are in `/tmp/work-provds3/out/`.
What it does:

- It refuses unless the destination entry is all zero and its in-use byte is 0.
- It copies the source slot's plaintext and rebinds the SteamID to the target's `+0x8`.
- It copies the source's load-screen entry, or keeps the empty one with `--no-summary`.
- It sets the in-use byte.
- It re-encrypts the destination entry and `USER_DATA010` with their own IVs.
- It checks that only those two entries changed, that every MD5 is valid, and that the plaintext matches.

| Output | Source -> slot 3 of `DS30000.sl2` | `dsc show` | Then `dsc migrate ... --target-slot 3 --last-played` |
|---|---|---|---|
| `mp220-to-3.sl2` | Michael's slot 2 "MP" + its entry (UD10: 235 bytes changed) | 4 characters. Slot 3 = MP Knight SL 9, 0:03:40, Iudex defeated. Container OK | DSR slot 5 **HAVAL** -> exit 0. **13/13 checks pass**: only `USER_DATA003` and `010` changed, the slot re-reads as HAVAL SL 9 (on the template's Knight row) with 9 items, the other 3 characters are unchanged, and +0xFE8 = 3 (`m1.txt`) |
| `plain-to-3.sl2` | Slot 2 with the **empty** load-screen entry (UD10: 1 byte, the in-use byte) | Reads as MP, because the reader takes the name from the slot | DS2 slot 1 **MIKE** -> exit 0, 13/13 checks (`m3.txt`). The writer filled in name, SL, time, soul memory and equip ids, but the FACE copy stayed the empty default (`b7.py`), so the load screen would show a default face until the game rewrites it (inferred). **Copy the template's entry** |
| `fixture-to-3.sl2` | er-save-manager fixture "invtest" (46 s, Iudex alive), padded with the 12 bytes of 0x0C, SteamID `0x0110000100000000` -> Michael's | Slot 3 = invtest Knight SL 9, 0:00:46, 0 bosses | DSR -> **refused** (exit 5): "Items[3..8] (Goods 589000..589005): not a DS3 goods/spell row". These are the template's own goods, see E9 (`m2.txt`, `m4.txt`) |
| (control) | the original file, slot 3 empty | - | exit 4: "no character in that slot ... never create one" |

The writer's own step, "slot 3 layout anchors resolve (directory chain, gaitem walk, FACE block, gesture list); version
0x62", passed on every cloned slot.

### E7. Fresh slots available (part b)

| Slot | Play | State | Label |
|---|---|---|---|
| er-save-manager fixture "invtest" (third party; source-available licence, **not redistributable**) | 46 s | Knight SL 9, souls 0, Iudex alive, 122 flags, Cemetery of Ash bonfire lit, CHR 0xA1. It holds the 6 Seamless Co-op goods (E9) | observed |
| Michael's DS30000 slot 2 "MP" | 220 s | Knight SL 9, souls 3152 = soul memory, deaths 0, Estus 151 x3, Ashen 191. Iudex Gundyr defeated (14000800-802, 14000816). Firelink Shrine lit (14000000). No Coiled Sword, so it has been placed. Respawn 4002950. Compared with the fixture's flag area: **24 extra bits, 1 missing**, in blocks 0, 3, 18, 19, 51, 67, 117 and 150. CHR section byte-identical to the fixture's. 71 bytes differ in section 0x50 and 14 in 0x48 (position). Every fixture flag in blocks 0, 3, 18, 19 and 20 is also set in slot 2 | observed |
| Michael's DS30000 slot 0 "MP" | 496 s | Knight SL 9. Iudex defeated, Coiled Sword still held, Firelink not lit, deaths 1, CHR 0xE11 | observed |
| BonfireCollection slots 0/2 | 1840 s / 397 s | Mod maps (header map byte 0x35, 0x2F). Not a vanilla template | observed |

Slot 2 is "the start of the game, 3 minutes in" (Iudex done, Firelink reached). It is the youngest vanilla slot Michael has.

### E8. Launcher code paths that decide which slot becomes the master

| # | Claim | Label | Evidence |
|---|---|---|---|
| 8.1 | `SaveWriteStep`, with no master: any game's selected slot is imported as the master ("no master character yet: '...' became the master") | observed in code | `src/DSCollection.Launcher.Model/Launch/SaveWriteStep.cs` lines 155-163 |
| 8.2 | `SaveWriteStep`, with a master that is not linked to this game and no slot chosen: it aborts with "pick the save and a character slot to write over" | observed in code | same file, lines 114-118 |
| 8.3 | `ReadBackStep`, with no master: "nothing to read back". A character Michael has just created in DS3 is therefore adopted only at the **next DS3 launch**, and only if that slot is selected | observed in code | `ReadBackStep.cs` line 67 |

### E9. Seamless Co-op goods block DS3 writes

| # | Claim | Label | Evidence |
|---|---|---|---|
| 9.1 | Goods ids 589000-589005 (0x4008FCC8..CD) are Seamless Co-op items: Crystalline, Stone, Blasphemous and Rusted Pendant, Ominous Tome and Taunter's Orb, "goods that only exist while the Seamless Co-op mod runs" | source | er-save-manager `DS3/data/seamless_items.csv`, `catalog.py` `is_seamless` @ d1731fd |
| 9.2 | `dsc import` of the fixture slot keeps them in `vaults.Ds3.nativeOnly`. `dsc write` of that master **back into the same slot** is refused: 6 problems, "not a DS3 goods/spell row" | observed | `/tmp/work-provds3/out/fixture3.launcher.json`. Run `dsc write out/fixture3.launcher.json --to out/fixture-to-3.sl2 --target-slot 3` |
| 9.3 | The mod probably gives these to any character that loads under Seamless Co-op. Then the DS3 home slot becomes unwritable as soon as Michael uses the Seamless path | inferred | 9.1. The fixture's author played it under Seamless (its 46 s include the pendants) |

## (a) Slot copy: what must change, what comes along, what can be reset

**Must change** (all applied in E6 to give a file that `Ds3SaveReader` and `Ds3SaveWriter` accept):

1. Entry `USER_DATA00d`: the source plaintext (0xC0004 bytes plus the 12 padding bytes), re-encrypted with the
   destination entry's own IV, then `MD5(IV + ciphertext)` in front.
2. The SteamID64 at `u32[0x58] + 0x6F` in that plaintext = `USER_DATA010 +0x8` of the target. This is the only DS3-specific
   edit. It is a no-op inside one account (E6 row 1).
3. `USER_DATA010 +0x1098 + d` = 1.
4. `USER_DATA010 +0x10A2 + 0x22A*d` = the source's 554-byte entry. Without it, the FACE copy, arm style and body/class
   stay the empty defaults until the game rewrites them (E6 row 2).

**Leave alone:** `+0xFE8` (let `MakeLastPlayed` set it, as it already does), the stale bytes after the entries (E3.5),
`USER_DATA011`, every other entry, and header +0x24 (unknown, E4.2). There is no per-slot serial or stamp to bump, unlike
DSR (E4.1).

**Destination slot:** the first slot whose in-use byte is 0 **and** whose entry is all zero. A slot deleted on the load
screen keeps its data with in-use 0 (save-ds3.md). Overwriting it is what er-save-manager's `copy_slot` does, but it
destroys a character the player might restore. Use it only if no never-used slot is left.

**Comes along** with the source entry: the whole world and history (E5.1). That covers bosses (and their CHR death bits),
bonfires and warps, NPC quest steps, pickups, shortcuts, position and respawn, NG+, gestures, visited regions, the storage
box, soul memory, play time, the death candidate, appearance, body type, class, the Estus/Ashen split and the +0xA3 weapon
level byte. The writer then replaces only name, stats, SL, souls, held items and equipment (write-ds3.md, "Plan fields").

**Can it be reset?** Only by starting from a younger slot. In theory slot 2 is within 25 flag bits of the fixture, plus
section 0x50, position and respawn (E7). But that diff is only known because a fresh game-written slot exists to diff
against. Most bits in blocks 51-150 have no known meaning, and sizes change in 0x40 and the gaitem table (E5.3). Treat
er-save-manager's world-state editors (E5.4) as player tools, not as a provisioning step.

## (b) A fresh template

A DS3 template is a game-written slot right after creation: the fixture's shape, Knight or another class, in the Cemetery
of Ash, Iudex alive. The nearest one Michael has is slot 2 (Iudex dead, Firelink lit). For "start DS3 from the
beginning" that is close enough. Michael's decision makes the question mostly moot, though: his DS3 character **is** his
own new game, created in the menu, with his class, gift, face and name. The launcher never needs a DS3 template in the
normal flow.

Where a DS3 template would still be used (restore, a second account), the rules are:

- **Settable safely by the writer:** name, stats/SL on the template's class row, souls, held items, equipment, and the
  load-screen name/SL/time/soul memory/equip ids.
- **Template-bound:** class byte, body and face, soul memory (matchmaking only), NG+, Estus/Ashen split, gestures, respawn
  and position, and the 0x24 value.
- **Must be rewritten:** the SteamID (E2).
- **Validation before use:** the slot reads with `Ds3SaveReader` with no layout warning; version 0x62; the directory
  chains; it holds no Seamless goods (E9) until the writer accepts them; NG+ 0; play time under 10 min; at most the
  Cemetery/Firelink flags.

## (c) Where a DS3 slot comes from: legal and practical

| Option | Practical | Legal/ToS (not legal advice) | Verdict |
|---|---|---|---|
| **1. Michael creates it in DS3** (the decision) | The game writes a valid, account-bound slot. The launcher adopts it after DS3 exits | Nothing is generated or copied | **Recommended, and the only normal path** |
| 2. Restore or copy from the launcher's own backups (`backups\ds3\...`, launcher-save-sync.md 1) | A slot copy (a) from a backup file into an empty slot of the current save, with the SteamID rebound. Covers a lost or corrupted save, a new PC or a new account | The player's own data | **Recommended as the recovery feature** (`Ds3SlotProvisioner`) |
| 3. Bundle a DS3 template with the launcher | It would have to be a sanitized **slot entry** (SteamID zeroed, as in the fixture), never a whole `.sl2`, because `USER_DATA011` is FromSoftware's regulation (E1.5). The only fresh slots at hand are Michael's own (his SteamID, name and face) and er-save-manager's fixture, whose licence forbids redistribution. It conflicts with the README rule "Save files are gitignored and never committed" | Slot bytes are game-generated state, not FromSoftware art, code or params (inferred). A whole save is not | **Not recommended**: nothing needs it |
| 4. Auto-boot DLL creates a character (New Game, class, gift, appearance, name keyboard, intro, quit) | The DLL presses Continue today (autoboot.md). Menu automation is long and breaks between versions, and it would take over the one step Michael wants to do himself | No issue | Not recommended |
| 5. Clone any existing played slot | Simple, but it brings that character's world (a) | No issue | Only as an explicit "duplicate this character" feature |

## Recommendation for "one DS3 character, launcher-managed DSR/DS2 copies"

**DS3 is created by the player and adopted. DSR and DS2 are provisioned from captured templates (sibling pages). A DS3
slot copy is only for recovery.**

1. **First run, with no master:** the launcher allows only DS3 and says "Create your character in DS3". After DS3 exits, it
   adopts the new slot. The new slot is the occupied slot that was not there before the launch. If several are new, the
   one with the newest play time wins, or Michael picks. Adopting means `Migrator.Import` with the slot's class and a DS3
   link (`AtRevision` = the master's revision), with nothing written. A DSR or DS2 launch with no master is **refused**, not
   imported (E8.1).
2. **First DSR or DS2 launch** of a master with no link there: provision that game's slot from its captured template
   (provision-dsr.md, provision-ds2.md), then the normal `SaveWriteStep` write.
3. **DS3 restore:** if the linked DS3 slot is missing (new PC, deleted save, other account), offer "restore from backup".
   It copies the slot from the newest `backups\ds3` file into the first never-used slot, using the four edits in (a),
   checked like a writer. Then the normal write brings it up to the master.
4. **Online rule.** The first write the launcher makes into DS3 (for example after DSR/DS2 progress) turns Michael's DS3
   character into a launcher-written one. From then on DS3 must launch only offline, on Seamless Co-op or on the private
   server, never on FromSoftware's servers. That is the same rule as DSR and DS2 (write-ds3.md item 9). Guard it: refuse a
   retail-online DS3 launch when `sync-ds3.json` records a write, unless `AutoBootSettings.OfflineConfirmed` is set or the
   Seamless/private path is used. An unmodded DS3 character, created but never written, is still the player's own. Even so,
   the simplest rule is "offline or private for all three games".
5. **Before Seamless Co-op is used with DS3:** the DS3 writer must accept the Seamless goods 589000-589005, at least as
   kept, game-bound items (E9). Otherwise every DS3 write after a Seamless session aborts.

**Required changes** (for their owners; this thread changed no code):

- **Core** (`Core/Games/Ds3`):
  - `Ds3SlotProvisioner` (`ISlotProvisioner`, shared with DSR/DS2). It takes a read-only input, a source slot (from a
    backup or another save) and a destination, and writes a new output. Checks:
    - only `USER_DATA00d` and `010` change;
    - the plaintext equals the source except the 8 SteamID bytes;
    - in-use is set, the entry is copied and `+0xFE8` is unchanged;
    - the other slots are byte-identical;
    - a re-read gives the source character.
  - Owner of `Ds3SaveWriter` / `ItemCatalog`: add the 6 Seamless goods (E9).
- **Launcher.Model:**
  - `SaveWriteStep`: refuse to adopt a master from DSR/DS2 (E8.1); provision there instead (sibling pages).
  - `ReadBackStep`, or a new `AdoptStep` after DS3 exits: adopt a new DS3 slot when there is no master (E8.3).
  - An online guard step (item 4).
- **Godot** (`src/DSCollection.Launcher`, not buildable here): on first run, show only "Create your character in DS3" and
  hide every slot picker. Add a "Restore DS3 character from backup" action on the DS3 page. Show "Offline / Seamless only"
  on all three games once the master is written.

**Risks, ranked:**

1. **The SteamID rule**: a slot copied from another account must be rebound. The game's check is source-only (E2.3).
2. **Header +0x24** is unknown. A restored slot carries the backup's value (consistent with its bytes). A same-file
   duplicate shares the value with its source (unknown effect).
3. **Seamless goods** make the DS3 slot unwritable (observed, E9) until the writer accepts them.
4. **Adopting the wrong slot** when Michael creates several characters in one session. Mitigation: newest play time, or ask.
5. **A cloud copy** (Steam Cloud) restoring the old file after a provision or restore: launcher-save-sync.md 8.4.
6. **Online ban** if a launcher-written DS3 character reaches FromSoftware's servers: the guard in item 4.

## Needs in-game check (ordered)

1. Copy `/tmp/work-provds3/out/haval-into-ds3-3.sl2` over a backup of `DS30000.sl2`, offline, with the same Steam account.
   The load screen must list 4 characters, with slot 4 "HAVAL" SL 9. Continue loads slot 4 (`+0xFE8` = 3).
2. Slot 4 spawns where MP (slot 2) stood, with the written Hard Leather set. Rest (durability 1 repairs), quit and reload.
   Check that the game rewrote the load-screen entry and header +0x24, and that MP (slot 3) still loads, which tells
   whether two slots sharing +0x24 matter.
3. `fixture-to-3.sl2` (a cross-file copy with the SteamID rebound) loads. That confirms the rebind is enough. Optional
   negative test: `fixture-norebind-to-3.sl2` (ID 0) should be refused or load as unbound (DSRSave's `unbound` case).
4. After one Seamless Co-op session, `dsc show` the DS3 slot and look for goods 589000-589005 (confirms E9.3).

## Sources

- **This repo:**
  - `docs/research/save-ds3.md` and `write-ds3.md`;
  - `docs/research/launcher-save-sync.md`;
  - `provision-dsr.md`, `provision-ds2.md`;
  - `src/DSCollection.Launcher.Model/Launch/SaveWriteStep.cs`, `ReadBackStep.cs`;
  - `src/DSCollection.Core/Launch/AutoBootSettings.cs` (read only);
  - `README.md` ("Honesty rules").
- **Hapfel1/er-save-manager** @ d1731fd70cb6675207acbf6e7bc224b3819128e2 (source-available, no redistribution; read only,
  nothing copied):
  - `src/er_save_manager/games/DS3/character_ops.py` (`copy_slot`, `transfer_slot`, `place_character`, `_DIR_*`,
    `_DIR_EMPTY_TEMPLATE`, `_patch_slot_steamid`);
  - `DS3/save.py` (0x1098, 0xFE8);
  - `DS3/slot.py` (docstring: sections, CHR);
  - `games/ds3_steamid.py`;
  - `DS3/data/seamless_items.csv`, `DS3/catalog.py`;
  - `docs/user-guide/dark-souls-3.md`, `README.md`;
  - fixture `tests/fixtures/DS3_slot0_sanitized.bin.zip` (read in `/tmp/work-provds3/fix`).
- **Piroshkiv/DSRSave** @ 69f926ac7fe02744b895bd78165e1bee747bf535 (Apache-2.0), `ds1-save-editor/src/apps/ds3/lib/`:
  `slotTransfer.ts`, `steamId.ts`, `constants.ts`, `SaveFileEditor.ts`, `Character.ts`.
- **alfizari/Dark-Souls-3-Save-Editor-PS4-PC** @ d818207 (MIT): `src/main_ds3.py` `import_save_from_data`, `src/Final.py`
  `_do_import_character`. Import writes over an occupied slot and keeps the destination's Steam ID; it never creates a slot.
- **Analysis scripts** (this thread, scratch only, Python `-I`, input copies only):
  `/tmp/claude-0/-home-user/3b695775-6537-5cd8-ad94-c51c0c1285bd/scratchpad/prov3/`:
  - `ds3.py` (BND4/AES/MD5, gaitem walk);
  - `a1.py` to `a9.py`, `b1.py` to `b8.py`;
  - `clone.py`.
- **Experiment outputs:** `/tmp/work-provds3/out/`:
  - `mp220-to-3.sl2`, `plain-to-3.sl2`, `fixture-to-3.sl2`, `fixture-norebind-to-3.sl2`;
  - `haval-into-ds3-3.sl2` + `.launcher.json`, `mike-into-plain3.sl2` + `.launcher.json`;
  - `fixture3.launcher.json`;
  - `m1.txt` to `m4.txt`.

  `dsc` was built from a repo copy in `/tmp/work-provds3/repo`.
