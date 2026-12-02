#pragma once
#include <cstdint>
#include <string>
#include <vector>

namespace autoboot {

enum class GameId { Unknown, Dsr, Ds2, Ds3 };

const char* GameName(GameId game);
GameId DetectGame();  // from the host executable's file name

// A static the game's code loads with a rip-relative instruction, found by AOB scan.
struct StaticRef {
    const char* name;
    const char* pattern;
    int relOffset;    // where the rel32 sits inside the match
    int instrLength;  // length of the instruction holding it
};

// A code patch applied only when its pattern matches exactly once.
struct CodePatch {
    const char* name;
    const char* pattern;
    std::vector<uint8_t> bytes;  // written at match + offset; must stay inside the pattern
    size_t offset = 0;           // where in the match the bytes go (context may come before them)
};

// What the boot driver can ask a game. Unknown means a static was not found (yet).
enum class Tri { No, Yes, Unknown };

class GameState {
public:
    explicit GameState(GameId game);

    // Retries unresolved scans; cheap once every static is found.
    void Resolve();
    bool Resolved() const;
    std::string Describe() const;  // which statics were found, for the log

    Tri PlayerLoaded() const;
    // The player's character object (DS3/DSR PlayerIns, DS2 PlayerCtrl), 0 outside the world.
    uintptr_t PlayerPtr() const;
    // The object that holds the player pointer ([WorldChrMan], DS2 [GameManagerImp]).
    uintptr_t WorldPtr() const;
    Tri Loading() const;
    // At the title screen (the player left the world by Quit Game). DSR and DS3: the in-game time, [GameDataMan]+0xA4
    // (SoulMemory's IGT read), is 0 there and keeps counting through load screens. DS2: no player and not loading.
    // Unknown until the statics are found; igtOut gets the time read (DSR, DS3).
    Tri AtTitle(int32_t* igtOut = nullptr) const;

    const std::vector<CodePatch>& LogoPatches() const { return logoPatches_; }

    // Resolved address of a static by name, 0 when not found (yet).
    uintptr_t Address(const char* name) const { return Addr(name); }
    GameId Game() const { return game_; }

private:
    GameId game_;
    std::vector<StaticRef> refs_;
    std::vector<uintptr_t> addresses_;  // parallel to refs_; 0 = not found yet
    std::vector<int> matchCounts_;
    std::vector<CodePatch> logoPatches_;

    uintptr_t Addr(const char* name) const;
};

}  // namespace autoboot
