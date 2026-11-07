#pragma once
// The overlay's ATTUNE tab for DSR: attune held spells, GearPort's ports included, which DSR's own bonfire menu does not
// list (DSCollection docs/research/dsr-attune-overlay.md; kit boot p18 attuned and cast a port through it). Off unless
// [attune] page = 1 in dscboot.ini. The rules and the game's memory layout are in dsr_attune_model.h (tested); this file
// is the glue: the refill hook (the rest signal), the Magic getter, the names, the per-frame rest detector and the page.
// The game is never paused; a change is written only while the player rests at a bonfire, and read back.
//
// In DSR, F1 and the start menu plate open the launcher as before; only while the player rests at a bonfire
// (OfferPanel) does F1 (or the pad's [attune] pad_button, View / Back by default) open the overlay's own panel with this
// tab, which also offers the launcher.
#include "games.h"
#include "imgui.h"

namespace autoboot {
namespace attune_page {

// The overlay's look, passed in so the page matches the panel (overlay.cpp owns the fonts and the palette).
struct Style {
    ImFont* title = nullptr;
    unsigned text = 0xD8D0C0, dim = 0x8F8676, bone = 0xE8DCC4, gold = 0xC9A55C, goldDim = 0x6E5A33, ember = 0xD9652B;
    void (*rule)() = nullptr;  // the panel's gold rule
};

// Overlay thread, once: reads [attune], and for DSR starts the hook thread (refill hook, Magic getter).
void Configure(GameId game);
// The tab can be drawn (DSR, page = 1, the hooks are in place).
bool Available();
// The panel should open for this tab now: Available and the player rests at a bonfire.
bool OfferPanel();
// The pad button that opens the panel at a bonfire (XInput bit; [attune] pad_button, default 0x0020 View / Back).
unsigned PadButton();
// Render thread, every frame in the world: the rest detector.
void Tick(unsigned long long now);
// Render thread, inside the panel's ATTUNE tab.
void Draw(const Style& style);

}  // namespace attune_page
}  // namespace autoboot
