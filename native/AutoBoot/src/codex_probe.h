#pragma once
#include "games.h"

namespace autoboot {
// Test-only discovery probe for "View in Codex" ([codex_link] probe = 1): see codex_probe.cpp.
namespace codexprobe {
bool Enabled();
void Install(GameId game);  // overlay thread, once in the world
void Tick();                // overlay thread, every tick: the dump key
}  // namespace codexprobe
}  // namespace autoboot
