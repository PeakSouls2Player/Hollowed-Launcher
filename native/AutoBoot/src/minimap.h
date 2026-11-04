#pragma once
#include <cstdint>
#include <string>

struct ID3D11Device;

namespace autoboot {
namespace minimap {

// An always-on minimap in a corner of the game (top right unless [minimap] corner says
// otherwise), drawn by the overlay's ImGui layer. On by default, as a permanent HUD ([minimap]
// enabled=0 in dscboot.ini turns it off); the hotkey (F3) hides and shows it. Its look (shape,
// size, opacity, colours, corner, zoom, turning with the player) is minimap_data.h's Style. It draws only while a player and position are readable. Maps come from the launcher's map export (minimap_data.h); the player's live
// position and map block are read from game memory with chains set in the ini, because no
// offsets are verified yet (docs/research/overlay.md). With probe=1 the log lists candidates.

bool Enabled();  // reads the ini once

// The player's position as last read by Tick (false when unreadable).
bool LastPosition(float out[3]);

// The map block the player is in as last read by Tick (m30_00_00_00), or "" when unknown.
std::string CurrentMapId();

// Overlay thread, about 10 times a second: reads the position and map block, loads the
// block's images when it changes (decoding happens here, off the render thread). player is
// the game's character object (GameState::PlayerPtr), world the object holding it.
void Tick(const std::string& game, uintptr_t player, uintptr_t world);

// Render thread, inside an ImGui frame. hidden = the panel or launcher is up.
void HandleHotkey(bool gameHasFocus);
// What the hotkey does: hide or show it (the [test] toggle_keys_at self-test calls it too).
void Toggle();
bool Visible();
void Draw(ID3D11Device* device);
// How far down the top-right corner the minimap reaches (0 when hidden or in another corner),
// so other corner notices sit below it.
float BottomEdge(float displayHeight);
// The minimap's square on screen as drawn this frame (false when it was not drawn).
bool MinimapGetRect(float* x, float* y, float* w, float* h);

}  // namespace minimap
}  // namespace autoboot
