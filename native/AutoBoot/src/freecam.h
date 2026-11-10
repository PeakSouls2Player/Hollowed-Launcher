#pragma once
#include "games.h"

namespace autoboot {

// Photo mode's free camera, in DSR, DS2 SotFS and DS3. The world keeps running: only the picture's point of view moves.
//
// Both games carry a camera manager whose per-frame update (DSR exe+0x2D1C90, DS3 1.15.2 exe+0x62DDF0; rcx = manager,
// xmm1 = step) ends with the render camera ("RendCam", DSR [mgr+0x18], DS3 [mgr+0x10]) taking the matrix (+0x10..+0x4F)
// and lens (+0x50..+0x5C) of the debug free camera ("DbgFreeCam", DSR [mgr+0x330], DS3 [mgr+0xE8]) when a dword switch
// (DSR [mgr+0x328], DS3 [mgr+0xE0]) is non-zero; everything after that in the update (the render view, culling) reads
// the render camera. Static reading of the shipped executables (docs/research/photo-freecam.md). The update is hooked:
// while the free camera is on, the hook writes its own matrix and the render camera's lens into the debug camera and
// sets the switch for that one call, then puts the switch back.
//
// DS2 SotFS renders from the active one of its CameraManager's operators instead: the hook switches the manager to its
// FreeCameraOperator with the game's own SetActive (index 0, the game copies its camera there), writes the pose into
// that operator after its own update, and switches back to the operator it came from when the free camera goes off
// (freecam.cpp, namespace ds2; all found by AOB).
namespace freecam {

// Checks the build's bytes and hooks the camera update. Safe to call again; false (and logged) on another build.
bool Install(GameId game);
bool Available();

// On: starts from the camera the game shows now. Off: the game's own camera again.
void SetOn(bool on);
bool On();

// One frame of movement, in the camera's own frame: right, up (world up) and forward in metres, yaw and pitch in
// radians. The render thread calls it; the game thread picks it up at the next camera update.
void Move(float right, float up, float forward, float yaw, float pitch);

// The free camera's position and the game's render camera position before the last update (self-test and log).
bool Position(float out[3]);
bool GamePosition(float out[3]);
// The game's camera before the last update: rows right, up, forward, position (the same layout the free camera writes).
bool GameRows(float out[4][4]);

// Places the free camera at eye, looking at target (world coordinates), at the next camera update. The rows the game
// gave are turned (yaw about world up, then pitch), never rebuilt, so the handedness stays the game's.
void LookAt(const float eye[3], const float target[3]);

}  // namespace freecam
}  // namespace autoboot
