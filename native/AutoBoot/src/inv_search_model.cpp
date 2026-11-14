#include "inv_search_model.h"

#include <algorithm>
#include <cstdint>

namespace autoboot {
namespace invsearch_model {
namespace {

// One code point from UTF-8 (a bad byte reads as itself).
uint32_t NextCodePoint(const std::string& s, size_t& i) {
    unsigned char c = static_cast<unsigned char>(s[i++]);
    if (c < 0x80) return c;
    int more = c >= 0xF0 ? 3 : c >= 0xE0 ? 2 : c >= 0xC0 ? 1 : 0;
    uint32_t cp = more == 3 ? c & 0x07 : more == 2 ? c & 0x0F : more == 1 ? c & 0x1F : c;
    for (int k = 0; k < more && i < s.size(); k++) {
        unsigned char n = static_cast<unsigned char>(s[i]);
        if ((n & 0xC0) != 0x80) break;
        cp = (cp << 6) | (n & 0x3F);
        i++;
    }
    return cp;
}

// A Latin letter with its accent dropped, lower case; 0 when cp is no letter or digit.
char Plain(uint32_t cp) {
    if (cp >= 'A' && cp <= 'Z') return static_cast<char>(cp - 'A' + 'a');
    if ((cp >= 'a' && cp <= 'z') || (cp >= '0' && cp <= '9')) return static_cast<char>(cp);
    static const char* const kLatin1 =  // 0xC0 .. 0xFF
        "aaaaaaaceeeeiiii"
        "dnooooo ouuuuyts"
        "aaaaaaaceeeeiiii"
        "dnooooo ouuuuyty";
    if (cp >= 0xC0 && cp <= 0xFF) {
        char c = kLatin1[cp - 0xC0];
        return c == ' ' ? 0 : c;
    }
    return 0;
}

std::vector<std::string> Words(const std::string& folded) {
    std::vector<std::string> out;
    size_t i = 0;
    while (i < folded.size()) {
        size_t j = folded.find(' ', i);
        if (j == std::string::npos) j = folded.size();
        if (j > i) out.push_back(folded.substr(i, j - i));
        i = j + 1;
    }
    return out;
}

bool StartsWith(const std::string& s, const std::string& prefix) {
    return s.size() >= prefix.size() && s.compare(0, prefix.size(), prefix) == 0;
}

// a and b differ by at most one slip: one letter changed, added, dropped, or two neighbours swapped.
bool OneSlip(const std::string& a, const std::string& b) {
    if (a == b) return true;
    size_t n = a.size(), m = b.size();
    if (n == m) {
        size_t i = 0;
        while (i < n && a[i] == b[i]) i++;
        if (a.compare(i + 1, std::string::npos, b, i + 1, std::string::npos) == 0) return true;  // changed
        return i + 1 < n && a[i] == b[i + 1] && a[i + 1] == b[i] &&
               a.compare(i + 2, std::string::npos, b, i + 2, std::string::npos) == 0;  // swapped
    }
    if (n + 1 != m && m + 1 != n) return false;
    const std::string& s = n < m ? a : b;  // shorter
    const std::string& l = n < m ? b : a;
    size_t i = 0;
    while (i < s.size() && s[i] == l[i]) i++;
    return s.compare(i, std::string::npos, l, i + 1, std::string::npos) == 0;
}

// The query word starts a name word with at most one slip (the name word's start of the same length, or one more or
// less).
bool SlipPrefix(const std::string& q, const std::vector<std::string>& nameWords) {
    for (const auto& w : nameWords) {
        for (size_t len : {q.size(), q.size() + 1, q.size() - 1}) {
            if (len == 0 || len > w.size()) continue;
            if (OneSlip(q, w.substr(0, len))) return true;
        }
    }
    return false;
}

}  // namespace

const char* const kSpaceKey = "SPACE";
const char* const kDeleteKey = "DEL";
const char* const kDoneKey = "OK";

std::string Fold(const std::string& utf8) {
    std::string out;
    bool space = false;
    for (size_t i = 0; i < utf8.size();) {
        uint32_t cp = NextCodePoint(utf8, i);
        if (cp == '\'' || cp == 0x2019 || cp == 0x2018) continue;  // apostrophes join: "havel's" -> "havels"
        char c = Plain(cp);
        if (cp == 0xDF) {  // German sharp s
            if (space && !out.empty()) out.push_back(' ');
            space = false;
            out += "ss";
            continue;
        }
        if (!c) {
            space = true;
            continue;
        }
        if (space && !out.empty()) out.push_back(' ');
        space = false;
        out.push_back(c);
    }
    return out;
}

int Score(const std::string& q, const std::string& name, bool allowSlip) {
    if (q.empty()) return 3;
    if (name == q) return 0;
    if (StartsWith(name, q)) return 1;
    auto qw = Words(q), nw = Words(name);
    bool all = !qw.empty();
    for (const auto& w : qw) {
        bool hit = false;
        for (const auto& n : nw)
            if (StartsWith(n, w)) {
                hit = true;
                break;
            }
        if (!hit) {
            all = false;
            break;
        }
    }
    if (all) return 2;
    if (name.find(q) != std::string::npos) return 3;
    if (!allowSlip) return -1;
    for (const auto& w : qw) {
        bool hit = false;
        for (const auto& n : nw)
            if (StartsWith(n, w)) {
                hit = true;
                break;
            }
        if (!hit && !(w.size() >= 4 && SlipPrefix(w, nw))) return -1;
    }
    return 4;
}

std::vector<int> Rank(const std::string& query, const std::vector<std::string>& names) {
    std::string q = Fold(query);
    std::vector<int> out;
    if (q.empty()) {
        for (int i = 0; i < static_cast<int>(names.size()); i++) out.push_back(i);
        return out;
    }
    std::vector<std::pair<int, int>> hits;  // score, index
    for (bool slip : {false, true}) {
        for (int i = 0; i < static_cast<int>(names.size()); i++) {
            int s = Score(q, names[i], slip);
            if (s >= 0) hits.push_back({s, i});
        }
        if (!hits.empty()) break;
    }
    std::stable_sort(hits.begin(), hits.end(), [](const auto& a, const auto& b) { return a.first < b.first; });
    for (const auto& h : hits) out.push_back(h.second);
    return out;
}

Jump PlanJump(int target, int count, int columns, int current) {
    Jump j;
    if (target < 0 || target >= count || target == current || count < 2) return j;
    if (columns <= 1) {
        if (target > 0) j.neighbor = target - 1, j.dy = 1;
        else j.neighbor = 1, j.dy = -1;
        return j;
    }
    if (target % columns != 0) j.neighbor = target - 1, j.dx = 1;
    else if (target + 1 < count) j.neighbor = target + 1, j.dx = -1;
    else if (target - columns >= 0) j.neighbor = target - columns, j.dy = 1;
    return j;
}

ViewJump PlanViewJump(int target, int count, int columns, int top, int rows, int current) {
    ViewJump j;
    if (target < 0 || target >= count || target == current || count < 2) return j;
    const int cols = columns >= 1 ? columns : 1, shown = rows >= 1 ? rows : 1, row = target / cols;
    auto visible = [&](int index) { return index >= 0 && index < count && index / cols >= top && index / cols < top + shown; };
    if (row >= top && row < top + shown) {
        if (cols > 1 && target % cols != 0) j.neighbor = target - 1, j.dx = 1;
        else if (cols > 1 && (target + 1) % cols != 0 && target + 1 < count) j.neighbor = target + 1, j.dx = -1;
        else if (visible(target - cols)) j.neighbor = target - cols, j.dy = 1;
        else if (visible(target + cols)) j.neighbor = target + cols, j.dy = -1;
        return j;
    }
    if (row >= top + shown) {  // below: the neighbour on the last row shown, then down
        j.top = row - shown;
        j.neighbor = target - cols;
        j.dy = 1;
        return j;
    }
    if (target + cols < count) {  // above: the neighbour on the first row shown, then up
        j.top = row + 1;
        j.neighbor = target + cols;
        j.dy = -1;
    }
    return j;
}

const std::vector<std::vector<std::string>>& Board() {
    static const std::vector<std::vector<std::string>> board = {
        {"A", "B", "C", "D", "E", "F", "G", "H", "I", "J"},
        {"K", "L", "M", "N", "O", "P", "Q", "R", "S", "T"},
        {"U", "V", "W", "X", "Y", "Z", "1", "2", "3", "4"},
        {"5", "6", "7", "8", "9", "0", "-", kSpaceKey, kDeleteKey, kDoneKey},
    };
    return board;
}

void BoardStep(int& row, int& col, int dx, int dy) {
    const auto& b = Board();
    int rows = static_cast<int>(b.size());
    row = ((row + dy) % rows + rows) % rows;
    int cols = static_cast<int>(b[row].size());
    col = ((col + dx) % cols + cols) % cols;
}

bool BoardFind(char c, int& row, int& col) {
    if (c >= 'a' && c <= 'z') c = static_cast<char>(c - 'a' + 'A');
    const auto& b = Board();
    for (int r = 0; r < static_cast<int>(b.size()); r++)
        for (int k = 0; k < static_cast<int>(b[r].size()); k++) {
            const std::string& key = b[r][k];
            if ((c == ' ' && key == kSpaceKey) || (key.size() == 1 && key[0] == c)) {
                row = r;
                col = k;
                return true;
            }
        }
    return false;
}

}  // namespace invsearch_model
}  // namespace autoboot
