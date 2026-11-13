#pragma once
// [attune] menu_range (DSR, 2026-11-13): lets Attune Magic list the GearPort spell ports. DSR builds the list from
// ShopLineupParam rows in the id range the bonfire talk script passes (cmd 1:28(10000, 10099) in all 75 bonfire ESDs) to
// the range setter (DSR 1.03.1 0x14071BB00: [[0x141C88D98]+0xDD8] = first, +0xDDC = last; the list walks first .. last-1,
// keeping rows with shopType 2 / equipType 4 whose material set the player holds). GearPort's dsr-attune-rows puts the
// ports' rows at 10100+, so the vanilla range never reaches them. A MinHook detour on the setter (placed after the world;
// MinHook detours on DSR code survive Arxan, p16) passes (10000, 10299) when, and only when, the game passes exactly
// (10000, 10099). RE: C:\Modding\scratch\attune-menu-re\FINDINGS.md (2026-11-13).
//   menu_range = 1: on; 0: off; missing / -1 (auto): on only if ShopLineupParam has a row at 10100 (the installed rows).
#include <cstdint>

#include "games.h"

namespace autoboot {
namespace attune_range {

constexpr int32_t kVanillaFirst = 10000, kVanillaLast = 10099, kWidenedLast = 10299, kProbeRow = 10100;

// The range setter: mov rax,[rip+x]; mov [rax+0DD8h],ecx; mov [rax+0DDCh],edx; ret (1 match in DSR 1.03.1).
constexpr const char* kSetter = "48 8B 05 ?? ?? ?? ?? 89 88 D8 0D 00 00 89 90 DC 0D 00 00 C3";
// The uniform param getter getter(out, id) with param index 0x19 = ShopLineupParam (0x1405319F0, the one the list uses).
constexpr const char* kShopGetter = "48 89 5C 24 08 57 48 83 EC 20 8B DA 48 8B F9 85 D2 0F 88 ?? ?? ?? ?? 33 D2 8D 4A 19";

// The last id the setter should receive.
inline int32_t Widened(int32_t first, int32_t last, bool on) {
    return on && first == kVanillaFirst && last == kVanillaLast ? kWidenedLast : last;
}

// ini value (1 on, 0 off, anything else auto) and whether the probe row exists -> on?
inline bool Decide(int ini, bool probeRowExists) { return ini == 1 ? true : ini == 0 ? false : probeRowExists; }

void Configure(GameId game);

}  // namespace attune_range
}  // namespace autoboot
