#pragma once
// What the Collection adds to the games' own menus, drawn as part of them: the inventory search's and the Codex's
// prompts as entries of each game's key guide (its own font, its own button icons, on its own guide line), and the
// search page as one of the game's own windows (its frame art, font, selection look and guide icons).
// The letters and icons come from the launcher's cache of the player's install (game_font.h, menu_style.h); without it
// the same layout is drawn with the launcher's EB Garamond and plain shapes.
// Shared by the overlay and test/native_ui_render.cpp, which draws it over saved frames of the real menus.
#include <windows.h>

#include <string>
#include <vector>

#include "games.h"
#include "imgui.h"

namespace autoboot {
namespace nativeui {

// ---- Which prompts the player reads: the pad's or the keyboard's, as the games switch theirs by the last device used.
void NotePad(bool connected, WORD buttons, SHORT lx, SHORT ly, SHORT rx, SHORT ry);  // render thread, every frame
void NoteKeyboard();                                                                // window thread: a key or mouse button
bool PadPrompts();
void ForcePrompts(int pad);  // tests: 1 pad, 0 keyboard, -1 as noted

// ---- Text in the game's own letters (falls back to the ImGui font given).
struct Pen {
    GameId game = GameId::Unknown;
    const void* font = nullptr;  // gamefont::Font
    ImFont* fallback = nullptr;
    float scale = 1;             // screen height / 1080
};
Pen PenFor(GameId game, ImFont* fallback, float scale);
// size: the text size on a 1080-line screen in the game's own terms (1 = its key guide's text).
float TextWidth(const Pen& pen, float size, const char* text);
// Draws with the text's left end at at.x and its line centred on at.y; returns the width.
float Text(ImDrawList* dl, const Pen& pen, float size, ImVec2 at, ImU32 col, const char* text);
// The height of a line of size-1 text on screen.
float LineHeight(const Pen& pen, float size = 1);
ImU32 GuideColor(GameId game);

// ---- Key guide entries.
struct Prompt {
    const char* padIcon;  // l3, r3, ok, cancel, x, y
    const char* padText;  // the fallback ring's letter
    const char* keyIcon;  // key_slash, key_f4, key_enter, key_esc ... (DSR has key caps in its font), may be null
    const char* keyText;  // the key's name, for a drawn key cap
    const char* label;    // "Search"
};
float PromptWidth(const Pen& pen, const Prompt& p, bool pad, float size = 1);
// The button or key alone (no label), its left end at at.x, centred on at.y; returns its width. draw false: measure.
float DrawButton(ImDrawList* dl, const Pen& pen, const Prompt& p, bool pad, ImVec2 at, float size = 1, float alpha = 1, bool draw = true);
// Draws "<icon>:<label>" with its left end at at.x, centred on at.y; returns its width.
float DrawPrompt(ImDrawList* dl, const Pen& pen, const Prompt& p, bool pad, ImVec2 at, float size = 1, float alpha = 1);

// Where our entries go on the game's key guide line: its vertical centre and the right end they are aligned to, as
// fractions of the screen (from real frames of each game's item pages, 2026-11-13).
struct GuideLine {
    float y, right;
};
GuideLine ItemGuide(GameId game);

// The entries of one frame are placed right to left on the game's guide line: BeginFrame resets the row, each
// GuideEntry takes the next place and returns its rectangle (display pixels: x0, y0, x1, y1) for clicks.
void BeginFrame();
// The open item page's own guide fills its line (DS3's equipment lists): our entries go on the help line above it.
void GuideOnHelpLine(bool on);
ImVec4 GuideEntry(ImDrawList* dl, const Pen& pen, const Prompt& p, ImVec2 display);
// An entry on its own (the Codex prompt over a talk or a bonfire), its left end at pos (fractions of the screen),
// with a soft shade behind it so it reads over the world.
ImVec4 LooseEntry(ImDrawList* dl, const Pen& pen, const Prompt& p, ImVec2 display, ImVec2 pos);

// ---- The search page.
struct SearchView {
    GameId game = GameId::Unknown;
    ImVec2 display;
    ImVec2 l0, l1;  // the game's item list area the page covers
    std::string query;
    bool replaceOnType = false;  // the query shows selected: typing replaces it
    bool padOrigin = false;      // opened by the pad: the letter board shows
    bool boardFocus = false;
    int boardRow = 0, boardCol = 0;
    const std::vector<std::string>* names = nullptr;  // every entry of the list, "" for an empty cell
    const std::vector<int>* results = nullptr;        // indexes into names, ranked
    int selected = 0;
    int* firstShown = nullptr;  // the first result row shown (kept by the caller, moved here to keep selected in view)
    bool caret = true;
    bool equips = false;  // the list is an equipment slot's: choosing a result equips it (the guide says so)
};
void DrawSearchPage(ImDrawList* dl, const SearchView& v, ImFont* fallback);

}  // namespace nativeui
}  // namespace autoboot

namespace autoboot {
namespace nativeui {

// The game's own menu sounds for the search page (cursor, decide, cancel), where the launcher has them from the
// player's install: snd_move.wav, snd_decide.wav, snd_back.wav in the game's menu style cache folder (MenuSoundCache).
// A game without them stays silent: a sound of another game would be worse than none.
enum class Sound { Move, Decide, Back };
void Play(GameId game, Sound sound);

}  // namespace nativeui
}  // namespace autoboot

namespace autoboot {
namespace nativeui {

// ---- In step with the game's own menu.
// The entries are known to be up from the game's menu code running, which is seen to stop a moment after the menu is
// gone; the games also fade a closing menu out. So an entry leaves on the menu's own close input (pad B or START, Esc,
// Q, Backspace), as the menu starts to go, instead of after it: PresenceAlpha gives the entry's opacity this frame: in
// over 90 ms when it appears, out over 70 ms from the close input, and back in if the menu is still there 0.4 s later
// (the press closed a box over it, not the menu). present false: gone at once.
struct Presence {
    bool was = false;
    ULONGLONG since = 0, leaveAt = 0;
};
float PresenceAlpha(Presence& p, bool present, bool closeInput, ULONGLONG now);
// The close input went down this frame (render thread; now = this frame's tick, the same for every caller).
bool CloseInput(ULONGLONG now, bool gameHasFocus, WORD padButtons);
// The opacity of the entries drawn after it this frame (GuideEntry, LooseEntry); BeginFrame sets it back to 1.
void SetEntryAlpha(float alpha);

}  // namespace nativeui
}  // namespace autoboot
