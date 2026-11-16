#pragma once
#include <d3d11.h>
#include <string>
#include <vector>

#include "games.h"

namespace autoboot {

// Photo mode, in all three games: F9 in the world (or "Photo mode" in the launcher over the game) hides the
// Collection's own overlay, holds the game's input (the world keeps running: nothing is paused or frozen), lays a
// filter over the picture and saves shots as PNG into the launcher's photo gallery
// (<photo dir>\<game>\<Game>_<date>_<time>_<filter>.png). Settings in [photo] of dscboot.ini:
//   enabled = 1, hotkey = F9, dir = the gallery folder (the launcher writes it; default %LOCALAPPDATA%\DSCollection\photos).
// Keys while it is on: Space / Enter shoot, Left / Right (Q / E) filter, Up / Down strength, V vignette, H hide the bar,
// F9 / Esc leave. Pad: A shoot, LB / RB filter, D-pad up / down strength, X vignette, Y hide the bar, B leave.
namespace photo {

void LoadSettings(GameId game);
bool Enabled();

// The render thread, once ImGui is up.
void Init(ID3D11Device* device, ID3D11DeviceContext* context);

// Each frame on the render thread, before the overlay decides what to draw. focus = the game window has the
// keyboard; inWorld = the player is in the world; blocked = the overlay or the launcher has the game now (no entry).
void HandleInput(bool focus, bool inWorld, bool blocked);

// The launcher (pipe "photo" "on" / "off") or the self-test.
void Request(bool on);

bool Active();
// The poll thread, every tick: the game's character object (GameState::PlayerPtr), for [photo] hide_player.
void SetPlayer(uintptr_t player);
// Photo mode is on and wants an ImGui frame this frame (the filter, the bar or the flash).
bool WantsFrame();
// Inside the overlay's ImGui frame: the filter over the whole picture and, unless a shot is taken this frame, the bar.
void Draw(ID3D11Texture2D* backBuffer);
// After the frame is rendered, before Present: saves the shot when one was asked for (without the bar).
void AfterRender(ID3D11Texture2D* backBuffer);
void OnResize();

// Filters, in the order the bar steps through them (tests and the launcher's gallery read the names).
const std::vector<std::string>& FilterNames();
// The shader's colour grade for one pixel (0..1 RGB in and out), the same maths as the HLSL, for the unit test.
void GradeCpu(int filter, float strength, const float in[3], float out[3]);

}  // namespace photo
}  // namespace autoboot
