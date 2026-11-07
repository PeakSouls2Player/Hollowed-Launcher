#pragma once
// The overlay's ATTUNE tab for DSR: attune held spells, GearPort's ports included, which DSR's own bonfire menu does not
// list (DSCollection docs/research/dsr-attune-overlay.md). Off unless [attune] page = 1 in dscboot.ini. The rules and the
// game's memory layout are in dsr_attune_model.h (tested); this file is the glue: the refill hook (the rest signal), the
// Magic getter, the names, the per-frame rest detector and the ImGui page. The game is never paused; a change is written
// only while the player rests at a bonfire, and read back.
#include "games.h"

namespace autoboot {
namespace attune_page {

// Overlay thread, once: reads [attune], and for DSR starts the hook thread (refill hook, Magic getter).
void Configure(GameId game);
// The tab is offered (DSR, page = 1, the hooks are in place).
bool Available();
// Render thread, every frame in the world: the rest detector.
void Tick(unsigned long long now);
// Render thread, inside the panel's ATTUNE tab.
void Draw();

}  // namespace attune_page
}  // namespace autoboot
