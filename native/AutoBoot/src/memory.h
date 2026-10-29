#pragma once
#include <windows.h>
#include <cstdint>
#include <string>
#include <vector>

namespace autoboot {

// One byte of an AOB pattern; wildcard bytes match anything.
struct PatternByte {
    uint8_t value;
    bool wildcard;
};

std::vector<PatternByte> ParsePattern(const char* text);

// The main module's mapped image. Arxan-packed games (DSR, DS3) decrypt their code at
// startup, so a scan that fails early can succeed a few seconds later.
struct ModuleImage {
    uint8_t* base = nullptr;
    size_t size = 0;
};

ModuleImage MainModule();

// Every match of the pattern in readable, committed pages of the image.
std::vector<uint8_t*> FindAll(const ModuleImage& image, const std::vector<PatternByte>& pattern, size_t maxMatches = 4);

// Resolves a rip-relative operand: address of the rel32 at match+relOffset,
// target = match + instrLength + rel32.
uint8_t* ResolveRelative(uint8_t* match, int relOffset, int instrLength);

// Fault-free reads of our own process memory. Pointers in a game that is still
// booting are often null or stale, and a bad read must not crash the game.
bool SafeRead(const void* address, void* out, size_t size);
bool ReadPtr(uintptr_t address, uintptr_t& out);
bool ReadI32(uintptr_t address, int32_t& out);

// Follows base -> [base] + o1 -> [..] + o2 ... like the pointer chains in cheat tables.
// Returns false as soon as any link is null or unreadable.
bool FollowChain(uintptr_t base, const std::vector<intptr_t>& offsets, uintptr_t& out);

// Writes code with every other thread of the process suspended, and refuses when a
// suspended thread's instruction pointer lies inside the patched range.
bool PatchCode(uint8_t* address, const uint8_t* bytes, size_t size, std::string& error);

}  // namespace autoboot
