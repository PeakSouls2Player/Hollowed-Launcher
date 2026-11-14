#pragma once
// The tested part of the inventory search (inv_search.h): how a typed query matches item names, the order the matches
// are offered in, how the game's cursor is brought to a match, and the pad's on-screen letter board.
// No Windows, no game: test/inv_search_model_test.cpp.
#include <string>
#include <vector>

namespace autoboot {
namespace invsearch_model {

// Lower case, accents dropped (Latin-1 / UTF-8 Latin letters), apostrophes removed ("Havel's" -> "havels"), every other
// punctuation mark a space, spaces collapsed and trimmed.
std::string Fold(const std::string& utf8);

// How well a folded name matches a folded query; lower is better, -1 = no match.
//   0  the name is the query
//   1  the name starts with the query
//   2  every query word starts a word of the name, in any order ("sword long" finds "Long Sword")
//   3  the query is inside the name ("sword" in "Broadsword")
//   4  as 2, with one typing slip in a query word of 4 letters or more ("lonh sword"); only when nothing matched exactly
int Score(const std::string& foldedQuery, const std::string& foldedName, bool allowSlip);

// The indexes of the names that match, best first; equal scores keep the list's own order (the game's sort).
// An empty query matches everything, in the list's order. Slips count only when nothing matched without one.
std::vector<int> Rank(const std::string& query, const std::vector<std::string>& foldedNames);

// The game's cursor goes to a match in two steps, so the game moves it the last step itself (its own scrolling, sounds
// and item text): it is first set next to the target, then one direction is pressed toward it.
// columns = the list's columns (1 = a plain list). neighbor = -1: nothing to set, the target is already highlighted or
// there is no neighbor (a one-item list); then set the cursor on the target itself if it is not.
struct Jump {
    int neighbor = -1;
    int dx = 0, dy = 0;  // the press: +1 right / down, -1 left / up
};
Jump PlanJump(int target, int count, int columns, int current);

// The same with the list's scrolling: the games redraw their cells only when they scroll themselves, so a target
// off screen gets its neighbour on the edge row (the rows shown set by top) and the press scrolls the target in.
// rows = rows shown at once; top = the first row shown now. Result top = the first row to set (-1: leave it).
struct ViewJump {
    int neighbor = -1;
    int dx = 0, dy = 0;
    int top = -1;
};
ViewJump PlanViewJump(int target, int count, int columns, int top, int rows, int current);

// The pad's letter board: rows of keys. A key is a letter, a digit, or one of the words below.
extern const char* const kSpaceKey;   // "SPACE"
extern const char* const kDeleteKey;  // "DEL"
extern const char* const kDoneKey;    // "OK"
const std::vector<std::vector<std::string>>& Board();
// The key reached from (row, col) by one step (dx, dy), wrapping around the board's edges.
void BoardStep(int& row, int& col, int dx, int dy);
// The key a character sits on, false when the board has none.
bool BoardFind(char c, int& row, int& col);

}  // namespace invsearch_model
}  // namespace autoboot
