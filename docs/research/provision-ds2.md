# Provisioning a DS2 character into an empty slot (research, evidence ledger)

Date: 2026-10-30. Thread: provision-ds2. Research only: no project code changed. The experiments ran in a copy of the repo
(`/tmp/work-provision-ds2`) on a copy of the save. `data/saves/DS2SOFS0000.sl2` had SHA-256 `8a8ad45d6164fd9c…` before and
after.

**The question.** Michael decided (2026-10-30) that there is **one character**. It is created in DS3, and the launcher
keeps DSR and DS2 copies of it behind the scenes. Today `Ds2SaveWriter` refuses an empty slot ("creating a character is
not supported", write-ds2.md). How can the launcher **create** a DS2 character in an empty slot so that the game loads it?

Labels:

| Label | Meaning |
|---|---|
| **observed** | Seen here in Michael's `DS2SOFS0000.sl2` (decrypted with the project's `Ds2SaveFile`), or in the alfizari sample save (`src/decrypted_output/`, 6 slots). The text says which. |
| **source** | Stated by another tool's code or docs (listed under Sources), and not contradicted by the saves. |
| **inferred** | My own reasoning from observed facts or sources. |
| **unknown** | Not located, not checked, or only the game can tell. |

Nobody can run DS2 here. Everything about how the game *reacts* is inferred or unknown, and is listed in section 9.

## Answer in short

1. **Slot copy works structurally in DS2, and it is simpler than in DS3.** A DS2 slot is two self-contained entries:
   - the character entry `USER_DATA00N`;
   - the world entry `USER_DATA0(10+N)`.

   It also has one 0x1F0-byte title-screen record, kept in two copies (`USER_DATA000` and `USER_DATA022`). The entries
   hold:
   - no slot index;
   - no Steam id;
   - no internal checksum;
   - and they have fixed sizes.

   **Observed:** copying slot 3 into empty slot 5 (both entries, plus both records), re-encrypting with each entry's own
   IV, gave a file that the project's reader lists with 5 characters. `Ds2SaveWriter` then accepted slot 5 and wrote a
   plan into it (section 4). Whether the game shows and loads such a slot is **unknown**. One tool author warns that a
   partly synced copy into a never-created slot stays blank (section 3.4).
2. **What comes along** with the cloned world entry is all of the source's world progress: event flags, map-local state,
   bonfires, bosses, NPCs, and picked-up treasure. Only a whole-entry swap resets it. So the source must be **young**.
3. **Recommended for DS2: "template clone".** The launcher captures, once, a fresh just-created DS2 slot from the
   player's **own** save:
   - the character entry;
   - the world entry;
   - the title record.

   It stores this as a launcher-private template. To provision a slot, it clones the template into the first empty slot,
   resets play time, deaths and the bloodstain, and then runs the normal `Ds2SaveWriter` plan.
   - Michael's slot 3 "test" (Sorcerer, 10:55, 0 bosses, 2 bonfires lit) can serve as the template today.
   - A bundled template is the fallback, not the default.
   - Automating DS2 character creation through the auto-boot DLL is **not** recommended. DS2's creation happens in the
     world (walk through Things Betwixt, talk to the crones), not in a menu.

## 1. What a DS2 slot is made of

Every entry is a chain of blocks. Each block is `u32 type, u32 version, u32 size, 20 zero bytes`, then `size` bytes of
data. Walking the chain ends exactly at the entry's length prefix (**observed**, all 23 entries).

| Entry | Blocks (offset: type/version/size) | What matters for provisioning | Label |
|---|---|---|---|
| `USER_DATA000` (6800 B) | `0x4`: 3/0x66/0x32C; `0x350`: 4/0x6D/0x1370; `0x16E0`: 13/0x102/0x388 | Block 3 holds the options and the **owner's SteamID64** as ASCII at `+0x39` (`0110000100bc614e`, the folder name). Block 4 is the Data List. | observed; er-save-manager `ds2_dsr_steamid.py` gives the same offset and says the game rejects the file under another account (source) |
| `USER_DATA001`-`010` (111,296 B) | 0/0x6F, 1/0x6D, 5/0x65, 6/0x6F, 10/0x6C (inventory), 12/0x66, 14/0x65, 13/0x102 | Stats and souls (block 0); name, class and **position** (block 1); bloodstain (block 6); inventory (block 10) | observed (block chain); field meanings: save-ds2.md, write-ds2.md, and below |
| `USER_DATA011`-`020` (501,936 B) | 2/0x67 (0x1D0A0), 7/0x65, 8/0x6B (event flags, bonfires), 9/0x69, 13/0x102 | All world progress (section 3.2) | observed; Ds2BossFlags.cs |
| `USER_DATA021` (2 MB) | none: `u32 compressed, u32 raw size, zlib` | The **embedded regulation** (param BND4), file-wide, not slot data | observed (header `454b0d00 c4e28a00 789c…`); er-save-manager `regulation.py` (source) |
| `USER_DATA022` (13,248 B) | `0x4`: 4/0x6E/0x1370; 13/0x102 | The second Data List copy | observed |

Block **13 / 0x102** sits at the end of every entry and holds uninitialised memory. In Michael's slots it contains
heap-pointer-like values such as `…f4 7f 00 00`. **Observed.** It is padding the game writes and, I infer, never reads.

### 1.1 Data List (title screen) record, per slot

- Record *k* (1-10) starts at `0x380 + 0x1F0·(k−1)` in `USER_DATA000`, and at `0x34 + 0x1F0·(k−1)` in `USER_DATA022`.
  That is the record "base" of save-ds2.md minus 0x154.
- The ten records fill block 4 exactly: `0x380 + 10·0x1F0 = 0x16E0`, the block's end. **Observed.**
- Before record 1 come 16 bytes:
  - u32 last-played slot (0-based, inferred in write-ds2.md);
  - u32 slot count (10);
  - 8 bytes `01 01 01 00 01 00 00 00`.

  Those 8 bytes are identical on Michael's save (4 slots) and on the sample (6 slots). So they are **not** an occupancy
  map. **Observed.**

| Record offset | What | Label |
|---|---|---|
| +0x000 | Appearance copy (er-save-manager `_CACHE_APPEARANCE_FROM_NAME = −0x18A`). Its first byte is alfizari's and er-save-manager's "slot has been entered" byte. | observed: non-zero on every used slot, 0 on empty ones; source |
| +0x0A0 | Equip ids (in `022` a mirror of the character's equip ids `+0x190`-`+0x240`; in `000` bare/naked) | observed (write-ds2.md) |
| +0x154+0x20 | 9 stats | observed |
| +0x154+0x36 | name | observed |
| +0x154+0x78 | **play time (s)**. It exists **only** here: 655 / 1297 do not occur as u32 in slot 3's or slot 1's character or world entry. | observed; er-save-manager ("play time exists only in those records") |
| +0x154+0x7C | map, decimal AABBCCDD (10020000 = m10_02 Things Betwixt) | observed |
| +0x154+0x80, +0x82 | SL, class | observed |
| +0x154+0x84 | `00 0d 00 02` on every used record of both saves | observed; meaning unknown |
| +0x154+0x88, +0x8C | u32 values found nowhere else in the file. Michael's MIKE: `0x27AD3A`, 6; his other 3 slots: 0, 0. Sample: `0x300D9F` on all 6 slots, then 11, 12, …, 16 in slot order. | observed; meaning unknown (maybe a creation counter) |
| +0x154+0x90 | `c0 01 0f 00` on every used record | observed; meaning unknown |

An **empty record is all zeros** in both copies, on both saves (**observed**).
sl2-analyzer: "Deleting a character in-game only clears its entry in the header title list … the title list is the
menu's source of truth" (**source**). Nothing else per slot marks occupancy. I checked `000` block 3, the 8 header bytes
and `021`. So the record is the only occupancy store I can find (**inferred** from two saves).

### 1.2 Empty slots on Michael's save

- Slots 5-10 have valid block chains (the same headers as an occupied slot).
- Their contents are uninitialised memory: pointer-like values in the stat fields, and a height-map-like byte ramp in the
  world entry.
- Character entries 005-010 are byte-identical to each other (MD5 `ca179bfc…`), and so are world entries 015-020
  (`ea8bc6fe…`). **Observed.**
- Each entry still has its own IV, so the encrypted blobs are unique. The writer's find-once rule (write-ds2.md) works
  for slots 5-10 (**observed**: each occurs once in the file).

So the game never reads an empty slot's entries; it builds a new character in memory and writes it out (**inferred**).
er-save-manager says the profile of an unused slot "is the same default character" as a pre-creation one. That is
**not** what Michael's file holds (observed: garbage, not a default character).

### 1.3 Things keyed by slot index

| Candidate | Finding | Label |
|---|---|---|
| A slot number inside the character or world entry | None. Diffing blocks 0, 1, 6 and 12 across slots 1-4 shows only character data. | observed |
| The Steam id inside slot entries | None (u64, low u32, ASCII and UTF-16 searched in all 23 entries; only `000+0x39`) | observed |
| Per-slot internal checksum or hash | None found (write-ds2.md review). Only the outer MD5(IV + ciphertext) per BND4 entry. er-save-manager checks only that MD5 ("damaged: its data does not match its checksum"). | observed + source |
| The last-played slot | Data List `+0x20` (0-based), already written by `MakeLastPlayed` | inferred (write-ds2.md) |
| Record position | Fixed stride 0x1F0; record N belongs to entries N and 10+N | observed; sl2-analyzer (source) |

## 2. How DS2 creates a character (why DS2 differs from DSR and DS3)

- In DS2 the character is created **in the world**. New Game plays the intro, and the player walks a default hollow
  through Things Betwixt to the crones' hut. Talking to them opens the creation menu: name, class, gift, look.
  - **Source:** er-save-manager `slot_state`: "The character is named in the tutorial, so a slot that has been entered
    exists before it has a name"; `SlotState.PRE_CREATION`.
  - Michael's notes: TB's crones Strowen/Griant/Morrel (`ds2-re-notes.md`).
  - General game knowledge.
- So a DS2 slot has **three** states (er-save-manager `SlotState`): never created, pre-creation (entered, no name yet),
  and character.
- **Michael's slot 4 is a pre-creation slot** (**inferred**, strongly). Evidence:
  - no name, SL 1, all stats 1, class byte 10, souls 0, bare hands;
  - its record's first byte is set (`0x4C`), which is er-save-manager's PRE_CREATION test;
  - its only lit bonfire is the mod bonfire 40250, and its last rested bonfire is `2a13 3a9d` (m19_42 / 40250);
  - its map is m19_42, which I take to be the Echoes of Lordran start map (**inferred**, not checked against the mod).

  This explains why import refuses it (`SL ≠ sum − 53`).
- **Consequence:** an auto-boot "create a character" run would need scripted *movement* through Things Betwixt and an
  NPC dialogue before any menu. Michael's notes do give a position pointer (`[[GameManagerImp]+0xD0]+0x90`), so a
  closed-loop walk is conceivable, but it is fragile (**inferred**). A pre-creation slot is not a usable target: talking
  to the crones would then run creation over the written stats and gear (**unknown**, not tested).

## 3. (a) Slot copy into an empty slot

### 3.1 Procedure (what must change)

For target slot N (empty: record all zero) and source S:

1. Character entry: plaintext `USER_DATA00S` becomes `USER_DATA00N`, byte for byte.
2. World entry: plaintext `USER_DATA0(10+S)` becomes `USER_DATA0(10+N)`, byte for byte.
3. Data List: copy the **whole 0x1F0-byte record** S over record N, in **both** `USER_DATA000` and `USER_DATA022`.
   - Do not sync a few fields the way er-save-manager does (section 3.4): a whole record also carries the
     `+0x84/+0x88/+0x8C/+0x90` bytes, the map, the stats and the unknown table, which a field sync leaves at zero.
4. Optionally (section 3.3), reset play time, deaths and the bloodstain.
5. Re-encrypt the four changed entries with **each target entry's own IV** and a new MD5. The plaintext lengths are
   unchanged, so no offset or BND4 header changes (the same method as `Ds2SaveContainer`; **observed**).
6. Do not touch:
   - `USER_DATA000` block 3 (SteamID, options);
   - `USER_DATA021` (regulation);
   - the other nine slots;
   - the 8 header bytes.
7. Then the normal `Ds2SaveWriter` plan applies name, stats, SL, souls, items, equipment and `MakeLastPlayed`. Its
   empty-slot refusal no longer applies, because record N now has SL ≥ 1.

In the same file, the source's entries and record are compatible by construction. Between files, entry sizes must match
(er-save-manager `check_export_fits`: "BND4 entry sizes are fixed …"). A slot holds no account, so a moved character
takes on the target file's account (er-save-manager DS2 guide; **source**, consistent with 1.3).

### 3.2 What comes along with the copy

| State | Where | Comes along? | Label |
|---|---|---|---|
| Global event flags (story, NPC quests, doors), boss once-killed flags | world block 8 `+0x26D34` (+ mirror `+0x604C`) | yes | observed location (save-ds2.md, Ds2BossFlags.cs) |
| Boss kill counts (event values) | world `+0x27B18` | yes | source (er-save-manager facts, Ds2BossFlags.cs) |
| Per-map records: generator kill counts, map-local killed flags (42 records, stride 0xB10) | world `+0x24`, `+0x276FC` | yes. "test" has data only for m10_02 (54) and m19_42 (21). | observed |
| Bonfires (ids, levels), last rested bonfire | world `+0x282CC`, `+0x284CC`, `+0x28ECE` | yes. "test": 2650 (TB) and 40250 lit; last rested TB 2650. | observed |
| Treasure taken, doors, NPC states | world entry (er-save-manager `WorldObjects`, `NpcStates`, located through the bonfire array) | yes | source |
| **Position** | character `+0x3A0` float3, `+0x3B0` rotation, `+0x3C0` packed map id (`0x0A020000` = m10_02). "test" stands at (−180.4, 12.0, −139.6) in TB. | yes | observed (values differ per slot and match each summary map) |
| A second map + position | character `+0x1840`-`+0x1854` (a copy of the position, or a respawn point) | yes | observed; meaning unknown |
| Bloodstain(s) | character `+0x1804`-`+0x1824`, a second one at `+0x1828`: souls u32, map, float3. MIKE: 30 souls in m10_02. ACHILLES: 99,999,999 souls in m19_42. "test": none (map −1). | yes | observed; layout inferred from these values |
| Deaths | character `+0x6C`, `+0xBC` (and `+0x1C6C`) | yes | observed (save-ds2.md) |
| Play time | Data List only | yes, because the whole record is copied | observed |
| Class, appearance, gender, covenant, NG+ counter, hollowing, torch time, soul memory, gestures, key items, Estus | character entry, plus record copies | yes | save-ds2.md; er-save-manager (`TORCH_TIME_OFFSET`, appearance) |
| SteamID, options, regulation | file-wide | no: they stay the target file's | observed |

### 3.3 What can be reset, and how safely

| Reset | How | Label |
|---|---|---|
| Play time → 0 | Record `+0x154+0x78` in both copies (done in the experiment) | inferred safe: a game-made value of a new character |
| Deaths → 0 | `+0x6C`, `+0xBC` (third copy `+0x1C6C` disagrees on the NG+2 sample) | inferred; the role of `+0x1C6C` is unknown |
| Bloodstain → none | Copy block 6's empty pattern from a slot that has none ("test": souls 0, map `0xFFFFFFFF`, floats 0) | inferred |
| Position | Keep the template's (a just-created character stands where creation left it). Moving to an arbitrary point needs the right map, a floor and the second copy at `+0x1840`. | not recommended; unknown |
| World progress → new game | Only by replacing the **whole** world entry with a fresh one (a template) | inferred |
| Single world flags in a played slot | Not recommended. Flags, per-map records, kill counts, treasure and NPC records are interlinked: a boss reset leaves its kill count or arena flag, and an NPC reset leaves map objects. er-save-manager exposes these one by one but makes no claim of a coherent reset. | inferred |
| Class byte | Not written by the writer. The plan's stats are interpreted against the slot's class (see 4). Changing `+0x404` and the record byte to another class has unknown effects. | unknown |

### 3.4 What other tools do

- **er-save-manager** (`games/DS2/character_ops.py`, `copy_slot` / `transfer_slot` / `import_character`, .ds2c export):
  - copies the character ("profile") and world ("big") entries whole;
  - then syncs only name, class, level, equipment (022), appearance and play time into both title records;
  - **refuses a never-created target unless forced**: "Writing character data into it directly will not make it appear
    at the load screen, even though the write itself succeeds. Create a throwaway character in this slot in-game first"
    (**source**; its evidence is not documented).

  My reading (**inferred**): its partial sync leaves record bytes such as `+0x84` (`0d … 02`), `+0x88/+0x8C`, `+0x90`,
  the map, the stats and the unknown table at zero in a never-created record. A whole-record copy (3.1, step 3) has none
  of these gaps. This is the **first in-game check**.
- **alfizari** (`src/ds2.py import_character` @ 4a804908) copies `USERDATA_N` and `USERDATA_N+10` from another save
  into the current slot and does not touch `000` or `022`. That only works over an existing slot (**source**).
- **sl2-analyzer**: in-game deletion clears only the title record (**source**). That fits the record being the authority.

## 4. Experiment (observed, structural only)

Program: `/tmp/work-provision-ds2/clone/Program.cs` (outside the repo, temporary). It uses `System.Security.Cryptography`
AES-CBC with `SL2Decryptor.GetScholarSaveKey()`, the BND4 table at 0x40 (stride 32: size `+8`, offset `+0x10`), and the
project's `Ds2SaveReader` and `Ds2SaveWriter`. Input: a copy of `data/saves/DS2SOFS0000.sl2`. Steps:

1. Clone slot 3 → slot 5 (3.1, steps 1-3), with the play time of record 5 set to 0.
   - An independent decrypt shows that only `USER_DATA000`, `005`, `015` and `022` differ.
   - In `000` and `022` only record 5 changed (bytes `0xB40`-`0xD26` and `0x7F4`-`0x9DA`).
   - `005` equals `003`, and `015` equals `013`. Every MD5 checks out.
2. `Ds2SaveReader.Read` lists 5 characters: MIKE, ACHILLES, test, (slot 4), test.
3. `Ds2SaveWriter.Write`, slot 5: name "PROVISION", stats 20 15 18 12 25 22 14 10 11, SL 94, souls 1234,
   `MakeLastPlayed`.
   - Result: `Ok = True`; it changed `USER_DATA005`, `000` and `022`; all its own checks passed.
   - `dsc show --slot 5` prints PROVISION, Sorcerer, SL 94, souls 1234, play time 0:00:00, and the template's gear.
4. Side finding: `dsc show` prints "Launcher refused by StatTranslator.Import: Ds2 INT = 10 is below the linked baseline
   14". The plan's INT 10 is below the Sorcerer class row, and DS2 stats are translated against the slot's class
   (launcher-save-sync.md 2.7: target class from the save). **A template should therefore be a Deprived** (every stat 6,
   the lowest DS2 baseline), so that any master fits (**inferred**).

The real save's SHA-256 was unchanged (`8a8ad45d…`).

## 5. (b) The fresh template

### 5.1 Michael's young characters (DS2)

| Slot | State | Data | Use as template |
|---|---|---|---|
| 3 "test" | **created** Sorcerer | 10:55 played; map m10_02 (TB); SL 11; souls 300; 0 deaths; no bloodstain; 0 of 41 bosses; 102 global flags; bonfires lit 2650 (TB) and 40250 (mod), rested at TB; per-map data only for TB and m19_42 | **Yes**: the best source today. Class Sorcerer (see 4). Its world carries Michael's mod's m19_42 state. |
| 4 (unnamed) | **pre-creation** (section 2) | SL 1, all stats 1, map m19_42 | No: creation has not run |
| 1 MIKE | created Swordsman | 21:37, Majula, a bloodstain of 30 souls | A fallback only: it carries 34 flags of progress and the Majula position |
| 2 ACHILLES | edited (`--max-stats`, `--light-all`) | 87 bonfires lit, SL 838 | Never |

All observed (`dsc show`; world flags and bonfires decoded with the save-ds2.md offsets).

### 5.2 Template recipe

- **Template content:**
  - character entry (111,296 B);
  - world entry (501,936 B);
  - the slot's record from `000` and from `022` (0x1F0 each, plus the source slot number);
  - SHA-256 of each part;
  - the SotFS entry sizes.
- **What the template must not contain:**
  - `USER_DATA000` block 3 (the SteamID);
  - `USER_DATA021` (FromSoftware's regulation data);
  - any other slot.
- **Clean-up when capturing** (all **inferred**, needs the in-game check):
  - name → the master's (the writer does it at provision time);
  - play time 0;
  - deaths 0;
  - no bloodstain;
  - optionally, zero the block-13 padding (uninitialised memory from the capturing PC; the game writes garbage there
    itself, so it does not read it).
- **Validity test before use:**
  - record SL ≥ 1;
  - name valid;
  - SL = sum − 53;
  - 0 bosses defeated;
  - at most 2 bonfires lit;
  - play time under 30 min;
  - not pre-creation;
  - entry sizes equal the target file's.

  Refuse a template that fails any of these.
- **What cannot be reset safely, so the template must already be in that state:**
  - creation and intro flags (they must stay set, or the tutorial might run again: unknown);
  - TB pickups the template character made (they stay gone for every copy);
  - the template's appearance and gender, which the master does not carry (DS3 looks cannot be translated);
  - the class byte;
  - the mod state in the world entry (m19_42 records): a template made with Echoes of Lordran assumes the mod.
    Michael's notes: on load DS2 keeps a bonfire only if its map is registered, so a vanilla game drops the mod bonfire.
    Other mod state in vanilla is **unknown**.

## 6. (c) Bundled template vs. captured from the player's install

| | Bundled with the launcher | Captured from the player's own install |
|---|---|---|
| What it is | Game-generated slot data (two entries plus a record), made once on the author's PC | The same data, read from the player's own `DS2SOFS0000.sl2` (a young slot), or from the slot the launcher just provisioned |
| FromSoftware assets | None if `021` (regulation) and all of `000` are left out; item ids and flags are facts. Save sharing is common practice. **Not legal advice; the legal status is unknown.** | Nothing leaves the player's PC |
| Repo rules | Conflicts with "save files are gitignored and never committed" (README honesty rules): a template is save data | No conflict |
| Version and mod coupling | Fixed to one SotFS version (entry sizes) and one mod state; the class and look are the author's | Matches the player's game version and mods by construction |
| Leaks | Block-13 padding holds memory fragments of the author's PC unless zeroed | None |
| Needs | Nothing from the player | A young slot to exist. Michael has one ("test"). A new player has none. |
| Automated creation (auto-boot DLL) | — | DS2: in-world walk plus dialogue plus the name keyboard; fragile, **not recommended**. (DSR and DS3 create in a menu; see their own pages.) |

### Recommendation for "one DS3 character, launcher-managed DSR/DS2 copies" (DS2 part)

**Template clone, captured from the player's own save, with a bundled template only as a labelled fallback.**

1. **Capture once:** a young, created slot of the player's own `DS2SOFS0000.sl2` (Michael: slot 3 "test") becomes
   `%LOCALAPPDATA%\DSCollection\templates\ds2\` (char, world, records, plus a manifest with SHA-256, source slot, game
   version and mod flag). The source slot is never changed.
2. **Provision** when the master has no DS2 link:
   - write a new copy of the save (never in place);
   - clone the template into the **first empty slot**, using the whole-record copy;
   - reset play time, deaths and the bloodstain;
   - run the normal plan with `MakeLastPlayed`;
   - verify;
   - link the master to that slot.

   Michael's four existing slots are never touched.
3. **Fallbacks, in order:**
   - (a) overwrite a young throwaway slot (today's behaviour; "test" qualifies);
   - (b) a bundled template, Deprived, vanilla, padding zeroed, kept out of git, labelled;
   - (c) ask once.
4. **No DS2 save file at all:** DS2 must be booted once to its title screen so that it creates the file with the
   player's SteamID, options and regulation. Then provision into that file. Whether DS2 writes the file before a New
   Game is **unknown**.

**Risks** (with the label of the underlying claim):

- **R1, the slot does not show or load** even with whole records (unknown; er-save-manager's warning). The first in-game
  check settles it. If it fails, fallback (a) still works today.
- **R2, class baseline:** a Sorcerer template refuses masters with INT below 14 (observed in 4). Use a Deprived template,
  or let the provisioner choose the template class (inferred).
- **R3, mod coupling:** a template made with Echoes of Lordran in vanilla DS2, or the reverse (unknown).
- **R4, unknown record bytes** `+0x88/+0x8C` are copied as they are; if they are a per-character id, two slots share
  one (unknown, and harmless offline: inferred).
- **R5, Steam Cloud / OneDrive** replacing the save (launcher-save-sync.md 8.4; unknown).
- **R6, online:** see section 7.

## 7. Online safety (Michael: never on FromSoftware's servers)

- A provisioned or launcher-written DS2 character is a modified character. It must run **offline** or on the private /
  Seamless Co-op path only.
  - er-save-manager warns that "unsafe items can get the account soft-banned online" (**source**).
  - Mod ids (Echoes of Lordran) are by definition not retail.
- The provisioning step should refuse to mark a slot ready when the launch mode is retail-online. It should reuse the
  launcher's offline guard (`AutoBootSettings.OfflineConfirmed`, read only).
- It must provision the file the mode actually plays: Seamless Co-op keeps its own save. launcher-save-sync.md 9 notes
  that the sync uses the retail `.sl2`; er-save-manager mentions a DS2 Seamless `.co2`.
- The template itself is harmless: it carries no account, and the slot takes the target file's SteamID (1.3).

## 8. Changes this needs (described here, not made; other threads own the code)

- **Core, a new `Ds2SlotProvisioner`** (or a `ProvisionFrom` option beside `WritePlan`; Games/Ds2):
  - `Capture(save, slot) → Ds2SlotTemplate`;
  - `Provision(input, output, template, targetSlot)`: the target slot must be empty (record all zero); copy the whole
    record into both copies; apply the resets; re-encrypt with each entry's own IV.
  - Its checks:
    - only `000`, `00N`, `0(10+N)` and `022` changed;
    - in `000`/`022` only record N changed;
    - every other slot reads identically;
    - the reader sees slot N.
  - `Ds2SaveWriter` keeps refusing empty slots. Provisioning is a separate, verified step before it.
- **Launcher.Model `SaveWriteStep`** ("master not in this game yet": today it aborts and asks for a throwaway slot):
  - provision into the first empty slot, then plan as now;
  - `SaveVerifier` must allow the world entry `USER_DATA0(10+N)` for a provisioning write (today it allows the DS2 slot,
    `000` and `022` only);
  - back up before the write, as now.
- **Godot launcher call site:** no new UI. It shows "DS2 copy created in slot N" in the step message. A template capture
  needs one confirmation the first time ("use slot 3 'test' as the DS2 starting point").
- **Tests:** clone into each of slots 5-10; refuse an occupied target, a pre-creation template, a played template and a
  wrong-size template; check that the real saves' SHA-256 is unchanged.

## 9. Needs in-game check (in order)

1. A clone of "test" into slot 5 (whole records) **shows on the DS2 load screen** with its name, level and look, and
   **loads**. Then repeat it after `Ds2SaveWriter` with `MakeLastPlayed`: Continue loads it.
2. The loaded character stands in Things Betwixt where "test" stood. Its TB bonfire is lit; play time and deaths show 0.
3. Quit and reload: the game re-saves slot 5 cleanly, and slot 3 is unchanged.
4. A Deprived template accepts a master whose stats are all ≥ 6. Level-up works.
5. The same with Echoes of Lordran loaded, and without it (mod coupling, R3).
6. Whether DS2 creates `DS2SOFS0000.sl2` at the title screen before any New Game (for fallback 4).

## Sources

- Michael's save: `data/saves/DS2SOFS0000.sl2` (read-only copy; SHA-256 `8a8ad45d6164fd9c…`), decrypted with the
  project's `Ds2SaveFile`.
- alfizari/Dark-Souls-2-Save-Editor-PS4-PC @ `4a804908ed51809b6bc4da32f7c06daf42eee0e8`:
  - `src/ds2.py` `import_character`;
  - `src/pc_import.py` (occupancy byte);
  - `src/decrypted_output/` sample.
  - https://github.com/alfizari/Dark-Souls-2-Save-Editor-PS4-PC
- Hapfel1/er-save-manager @ `d9b160f98f795b6ae09c7ecb625e5180022e3e31` (source-available license; facts only, no code
  copied):
  - `src/er_save_manager/games/DS2/character_ops.py` (copy/transfer/import, the never-created warning);
  - `games/DS2/save.py` (`SlotState`, the caches, `is_slot_initialized`, entry map);
  - `games/DS2/regulation.py` (entry 21);
  - `games/ds2_dsr_steamid.py` (SteamID at entry 0 `+0x39`);
  - `docs/user-guide/dark-souls-2.md`.
  - https://github.com/Hapfel1/er-save-manager
- darthdemono/sl2-analyzer @ `8b77baf59647252e92487f6752bb797e94c084b1`: `sl2/ds2.py` (deletion only clears the title
  record). https://github.com/darthdemono/sl2-analyzer
- Michael: `data/ref/michael-code/ds2-re-notes.md`:
  - the TB crones;
  - the PlayerCtrl position pointer;
  - the bonfire table and "keeps a bonfire only if its map is registered";
  - the last rested bonfire `+0x28ECE`.
- Project docs: save-ds2.md, write-ds2.md, launcher-save-sync.md, autoboot.md, `Ds2BossFlags.cs`,
  `SaveLocationsTests.cs` (SteamID folder name).
