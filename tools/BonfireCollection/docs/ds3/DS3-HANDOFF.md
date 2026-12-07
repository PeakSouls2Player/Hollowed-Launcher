# Echoes of Lordran → DS3: handoff brief (start here)

Everything a new DS3 project or session needs, from the DS1+2 project (Oct 2026). Read the three PDFs next to this file for the full detail:
1. `DS3-Trilogy-Migration-Strategy.pdf`: why DS3, what transfers, architecture, the plan for each system, effort
2. `DS3-Migration-Part2-Right-First-Time.pdf`: research findings, the detailed Phase 0 plan, the ID plan, the regression suite
3. `DS3-Migration-Part3-Pipeline.pdf`: the pipeline (shared model, rule tables, whole-game waves)

## Goal
DS1 (from DS Remastered), then DS2 SotFS, rebuilt as fully playable areas inside Dark Souls III: maps, bosses, NPCs, items, music, sounds, enemies. One save and one character, with DS3's rules. Efficiency is the top priority.

## Decisions already made by Michael
- Move to DS3, DS1 first, then DS2. The DS2 build ("Echoes of Lordran" in DS2) is frozen; its slice can be released as a showcase.
- **Whole-game waves** (not area slices): after Phase 0, Wave 1 makes all of Lordran walkable (all 17 maps, collision, navmesh, objects), then items, then objects by class, then events/talk/NPCs, then enemies by skeleton family, then atmosphere/sound/effects, and last the unique bosses and set pieces.
- **Pipeline first, universal rules:** DS1 reader → engine-neutral Lordran model → rule TABLES per class (not per instance) → ID plan → DS3 writers → gate + coverage + blast-radius diff reports. Every build runs on all 17 maps. Overrides are explicit and counted; when three look alike, they become a rule.
- **Minimal game launches:** Michael's walkthrough is the final check per wave, not the way bugs are found. Use (1) an offline virtual walkthrough (player-capsule sim on our collision query code, enemy chase on the navmesh, event/talk/AI sims), (2) offline renders comparing DS1 with ours, (3) boot once and hot reload (params live; maps, events and effects by warping out and back), with the DS3 debug menu for noclip, warp, god mode, freezing AI and showing hitboxes, and (4) an unattended DLL test tour. Target: about one boot per wave.
- The DS3 DLC is NOT needed. The mod must not depend on DLC assets.
- Keep DS3's player rules; DS1 enemies stay 1:1, calibrated with per-area tiers.

## Standing rules (from the DS2 work)
- Every fix is project-wide: fix it at the rule or converter level and add a gate check.
- Offline only. Never take modded DS3 online. Use Steam offline mode (Michael switches it himself), a firewall rule, and our DLL's offline guard. Never select an online menu option. Use a separate save file, and back up saves.
- Fogs exactly as in DS1 single-player (no multiplayer-only walls; mist and wall always together). Bosses spawn only through the fog; the fog closes during the fight and clears on defeat.
- NPCs and enemies look like DS1 (DS1 models, faces, armor). Duplicate items use the host game's item. DS1's own "being grabbed" animations are ported.
- The repo never contains game data: the content pack is built from each player's own installs. Public repo: https://github.com/PeakSouls2Player/EchoesOfLordran (MIT). Push only when Michael asks.
- Token efficiency: short sessions, tools print summaries and failures only, few screenshots, batched work, lighter model for mechanical work, no parallel agents or deep research unless asked.
- Michael likes text progress bars for jobs in flight. When he sends "?", he wants a status update.

## Key research findings
- Loader: **me3** (officially supports DS3); Mod Engine 2 (archived July 2024) as the fallback.
- **Critical path:** no public tool generates DS3 hknp collision or Havok AI navmeshes. Build our own, proven OFFLINE by rebuilding vanilla DS3 collision and navmesh from their own triangles and comparing millions of ray and path queries. Don't rely on leaked Havok SDK tools.
- DS3 is DS1's descendant: Havok animations, Lua battle-goal AI (NpcThinkParam Battle Goal ID + goal_list), EMEVD, talk ESD, single-row params, MSB3, connect-collision streaming. Animations must be registered in the behbnd. Use DS3PortingTool-style XML remap tables for TAE events, animation IDs and sound IDs.
- DS3 map IDs that are never used offline: m36 (cut), plus arenas m46/m47 (DLC1) and m53/m54 (DLC2). These are the fallback if new map IDs (m10–m18) don't load.
- DS3 debug menu mod (Nexus darksouls3 mod 424); open-source DS3 practice tool.
- DS2 lessons: the host only saves flags in blocks it knows about (build an append-only flag-slot table); generated helper geometry must inherit draw groups; check skeleton leg/foot chains; check the walkability audit at the host's player size.

## Phase 0 (2–3 weeks, Asylum only, go/no-go)
Offline (no launches):
- 0.1 DS3 survey (formats, Havok classes, ID ranges, limits)
- 0.2 Havok round-trip of every DS3 file kind
- 0.3 Collision builder (hknp + hkcd tree), proven against vanilla
- 0.4 Navmesh builder, proven against vanilla
- 0.5 Behbnd/anibnd/TAE/chrbnd writers and the DS1 Hollow
- 0.6 Asylum build plus all gates

Then launch L1 (and L2 if needed) with tests:
- L1 map loads (m18_01, or the m54 fallback)
- L2 audit spots are walkable
- L3 Hollow chase and fight
- L4 objects (door, gate, ladder, bonfire, fog)
- L5 flag persistence per candidate range
- L6 DS1 music, sound and voice
- L7 offline guard refuses an online launch

**Stop and reassess** if 0.3 or 0.4 can't match vanilla after about a week.

## Prerequisites on the PC
DS3 base game (latest patch) installed, plus DS Remastered (the source). The existing workspace and tools (Lordran.Tools, SoulsFormatsNEXT, Smithbox, UXM) are at C:\EchoesOfLordran.

## Estimate
DS1 in DS3: 13–19 weeks including Phase 0. DS2 into DS3 afterwards: 10–16 weeks.
