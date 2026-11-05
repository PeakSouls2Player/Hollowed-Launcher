#pragma once

struct ID3D11Device;

namespace autoboot {
namespace perfhud {

// A small performance readout over the game ([perf] in dscboot.ini), drawn by the overlay's
// ImGui layer in the minimap's corner (top right unless [minimap] corner says otherwise), against
// the screen edge with the minimap stacked below it. Off unless the launcher turns it on
// (Settings > Performance); the hotkey (F4) hides and shows it while playing.
//
// [perf] enabled = 0|1 (0), detail = fps | standard | full (standard), hotkey = F4,
// target = the frame rate the game is capped at (60), which colours the numbers.
//   fps:      the frame rate alone, in a small pill.
//   standard: frame rate, 1% low, frame time and a frame time graph.
//   full:     standard plus the game's CPU use, memory and video memory.
// Frame times are Present to Present on the game's swap chain, as other frame counters measure.

bool Enabled();  // reads the ini once

// Render thread, on every Present of the game's swap chain, drawn or not.
void OnPresent();

// Render thread, inside an ImGui frame.
void HandleHotkey(bool gameHasFocus);
// What the hotkey does: hide or show it (the [test] toggle_keys_at self-test calls it too).
void Toggle();
bool Visible();
void Draw(ID3D11Device* device);

// The room the HUD takes in its corner, gap included, so the minimap there moves away from the
// screen edge by this much (0 when hidden). Already scaled to the display height.
float StackHeight(float displayHeight);
// How far down from the top the HUD reaches when it sits in a top corner (0 otherwise), so
// corner notices sit below it.
float BottomEdge(float displayHeight);

}  // namespace perfhud
}  // namespace autoboot
