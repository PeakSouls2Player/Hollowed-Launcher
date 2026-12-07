# Echoes of Lordran: DS3 migration strategy (proposal, 2026-10-26)

Decision needed from Michael. Nothing in the DS2 build changes until you decide.

## Recommendation in one paragraph

Moving to Dark Souls III is the better long-term base, and the reasons are technical, not just the bigger player base:
DS3 is DS1's direct descendant (same event-script language, same Lua AI, same TimeAct, plain Havok animations, no
Morpheme). The hardest parts of our DS2 work (translating DS1 events into DS2's state machines, rebuilding DS1 animation
graphs as Morpheme networks, DS2's crypto/streaming/memory quirks) mostly disappear. Ship the current DS2 slice as a
showcase, freeze it, and start a **DS1-in-DS3 vertical slice (Asylum → Firelink → Burg)** with the same rules-plus-checks
method. Bring DS2 content into DS3 only after DS1 is complete.

## Why DS3 is easier for DS1 than DS2 was

| Area | DS1 → DS2 (what we fought) | DS1 → DS3 |
|---|---|---|
| Events | DS1 EMEVD had to be translated into DS2 event ESD state machines (EmevdTranslator, flag-slot rules, boss-idle bugs) | DS3 uses EMEVD too: largely an instruction remap, many instructions identical |
| Enemy AI | DS1 Lua decompiled, then translated to DS2 ESD/logic params | DS3 uses Lua battle AI: DS1 goals port nearly directly |
| Animation | Morpheme networks had to be generated per character (NMB writer, pool crashes, IK crashes) | Plain HKX animations + TAE: convert Havok 2010 → 2014 and remap TAE events |
| Talk | DS1 talk ESD → DS2 talk ESD translation | Same family of talk ESD as DS1 |
| Loader | Our own dinput8 loader: archive crypto bug, map streaming gate, NMB pool growth | Mod Engine 2 (community, open source) loads loose files; we keep only small extras |
| Map size limits | 42-map cap, neighbour streaming gate, draw groups | DS3 handles many more maps; MSB/collision formats well documented (Smithbox/DSMapStudio) |
| Combat | DS1 enemies on DS2 rules (damage id ranges, hit chains) | DS3's damage/param system is closer to DS1's (same AtkParam/BehaviorParam lineage) |
| Modding scene | Small | Large (Smithbox, ME2, Seamless Co-op for DS3, many contributors) |

## What transfers from the current project

- **Directly reusable:** DS1 extraction and readers, the DS1 content census (docs/ds1-content), item/flag/bonfire mapping
  tables, the DS1 Lua AI decompiler, FLVER/texture conversion code, the translation-rules method itself.
- **Reusable as designs (port the code):** the offline gate and its checks (reach-check navmesh replay, fog-check,
  breakable-check, boss-idle event-sim, npc-head-check, obj-draw-check, hit-chain-check), the route bot (needs DS3
  addresses), sandboxes + 3-way merges, the "fix the rule project-wide" rule.
- **Mostly not needed in DS3:** EmevdTranslator → ESD, the Morpheme/NMB writer, the archive-crypto and streaming loader
  work, DS2-specific rules (damage id ranges, Travel page hooks).
- **Must be built new:** DS3 map porting (MSB3, collision HKX 2014, navmesh, lighting/GI and env maps), Havok 2010 → 2014
  animation conversion, DS3 TAE event mapping, DS3 param/regulation writing, the Travel/bonfire-page split for DS3's menu,
  DS3 save tools for the test character.

## Phasing

1. **Phase 0 (now): freeze DS2.** Tag the current repo state as "Echoes of Lordran for DS2 — Asylum to Blighttown
   preview", post the Reddit write-up and video, keep the repo public for anyone who wants to continue it.
2. **Phase 1: DS3 foundation (first weeks).** Set up Smithbox + Mod Engine 2, DS3 unpack, and a minimal pipeline that
   places one DS1 map (the Asylum) as a new DS3 map with collision, one bonfire, one DS1 enemy with its own animations
   and Lua AI, and DS1's events running. Port the gate's core checks (reach-check, fog-check, boss-idle) on day one.
3. **Phase 2: DS1 vertical slice.** Asylum → Firelink → Burg → Parish, with bosses, NPCs, items, breakables, music,
   lighting. Route bot running unattended on every build.
4. **Phase 3: all of DS1 (including Artorias of the Abyss).** Areas in parallel (one agent per area, each through the
   same gate), contributors take areas or systems.
5. **Phase 4: DS2 into DS3.** The reverse of what hurt us: DS2's Morpheme animation graphs have to become plain HKX +
   TAE. Start with DS2 weapons/armor/spells (easy), then maps, then enemies.

## The streamlined pipeline (how we go fast and stay seamless)

Goal: DS1 and DS2 as full explorable, playable areas in DS3, with bosses, NPCs, items, music, sounds and enemies. The
efficiency comes from never hand-porting: every area goes through one automated pipeline, and nothing reaches you until
the gate and the bot pass.

1. **One command per area:** `build-pack --map <area>` converts the whole area: map pieces and collision, navmesh,
   objects and breakables, lighting/fog/sky, enemies (model + skeleton + animations + Lua AI + params), NPCs (+ talk,
   shops, quests), items and treasure, events (EMEVD), bosses (fog gates, arenas, music), sounds and music banks.
2. **Shared translation rules, not per-area fixes:** each rule is written once (e.g. "DS1 fog wall → DS3 fog gate") and
   applies to every area, DS1 and later DS2. A bug found anywhere becomes a rule fix plus a check.
3. **Automatic gate on every build:** walkability replay of the source game's navmesh, fogs, bosses idle until the arena,
   breakables, NPC looks, hit chains, sound/bgm, travel. Nothing ships with a failure.
4. **Route bot every night:** walks every route unattended (god mode, enemies passive), reports stuck spots, falls,
   crashes and missing loads with screenshots, so you test content, not walls.
5. **Parallel areas:** once the base works, several areas are converted at the same time by separate agents and merged;
   contributors can take areas too.
6. **Seamless connections:** areas are joined the way DS1 joined them (walkable seams, shared bonfire network, a
   Lordran/Drangleic page in travel), and entry from DS3 through an item or a bonfire, like a DLC.
7. **Order of content types within an area:** geometry + walkability first (so the bot can run), then enemies and
   bosses, then NPCs/items/events, then audio and lighting polish.

## DS1's slower combat in DS3

DS3's player is faster (rolls, sprint, animation cancels) than DS1 enemies were tuned for. Options, can be mixed:
- **Keep DS1 enemies 1:1 and rebalance numbers only** (HP, damage, poise, tracking) per area: least work, keeps feel.
- **DS1 rules inside Lordran:** a Lordran-only SpEffect that slows player roll/recovery a little and changes equip
  load, like a DLC-wide rule. Toggleable.
- **Per-boss tuning pass** (tracking, delays) as a later polish item.
Recommendation: start with 1:1 + numeric rebalance, decide on the Lordran rule after the slice is playable.

## How contributors fit in

- Public repo with the same rules: no game files, every fix is a rule plus a check, the gate must pass.
- Natural work units: one DS1 area, one boss, one system (covenants, NPC quests, ladders), one check.
- A setup script (like setup.ps1) for DS3: Smithbox, ME2, unpack, build, run the gate.
- Seamless Co-op for DS3 exists, so co-op testing by contributors is realistic.

## Effort (honest ranges, with today's agent-heavy workflow)

| Milestone | Estimate | Main risk |
|---|---|---|
| Phase 1 foundation (one DS1 map + enemy + events in DS3) | 2–4 weeks | Havok 2010 → 2014 animation conversion; DS3 lighting |
| Phase 2 slice (Asylum → Parish, playable) | +3–6 weeks | per-area polish found by play-testing |
| Phase 3 all of DS1 | +2–4 months | volume; parallel areas help |
| Phase 4 DS2 into DS3 | months, not started before DS1 is done | Morpheme → HKX conversion |

These are estimates, not promises: the DS2 work showed most of the time goes to engine quirks that only appear in game.

## What I need from you

1. Go / no-go on moving to DS3.
2. OK to freeze the DS2 build as a showcase (tag + release notes), with no further DS2 work.
3. Confirm DS3 is installed on this PC (Steam) and that Mod Engine 2 + Smithbox may be downloaded (from their official
   GitHub releases).
