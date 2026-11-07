#include "travel_tabs_model.h"

#include <algorithm>
#include <cstdlib>

namespace autoboot {
namespace travel_tabs {

bool ShouldShow(const Session& session, bool pipeConnected, bool travelMenuOpen, int loadedSlot) {
    if (!travelMenuOpen || !session.crossMode || !pipeConnected) return false;
    // A slot that can be read must be the shared character's: Classic characters in the same save keep the native menu.
    if (loadedSlot >= 0 && session.sharedSlot >= 0 && loadedSlot != session.sharedSlot) return false;
    return true;
}

const char* TabCaption(const std::string& game) {
    if (game == "dsr") return "DS1";
    if (game == "ds2") return "DS2";
    if (game == "ds3") return "DS3";
    return "?";
}

// Virtual-key codes (WinUser.h), spelled out so this file stays free of Windows.
namespace vk {
constexpr int Back = 0x08, Tab = 0x09, Return = 0x0D, Shift = 0x10, Control = 0x11, Alt = 0x12, Escape = 0x1B,
              Space = 0x20, PageUp = 0x21, PageDown = 0x22, End = 0x23, Home = 0x24, Left = 0x25, Up = 0x26,
              Right = 0x27, Down = 0x28, Insert = 0x2D, Delete = 0x2E, F1 = 0x70, Semicolon = 0xBA, Equals = 0xBB,
              Comma = 0xBC, Minus = 0xBD, Period = 0xBE, Slash = 0xBF, Backtick = 0xC0, OpenBracket = 0xDB,
              CloseBracket = 0xDD, Quote = 0xDE;
}

PageKeys DefaultPageKeys(const std::string&) { return {vk::OpenBracket, vk::CloseBracket}; }

int KeyByName(const std::string& raw) {
    std::string n;
    for (char c : raw) n += static_cast<char>(c >= 'A' && c <= 'Z' ? c - 'A' + 'a' : c);
    if (n.size() == 1) {
        char c = n[0];
        if (c >= 'a' && c <= 'z') return 'A' + (c - 'a');
        if (c >= '0' && c <= '9') return c;
        switch (c) {
            case '[': return vk::OpenBracket;
            case ']': return vk::CloseBracket;
            case ';': return vk::Semicolon;
            case '\'': return vk::Quote;
            case ',': return vk::Comma;
            case '.': return vk::Period;
            case '/': return vk::Slash;
            case '-': return vk::Minus;
            case '=': return vk::Equals;
            case '`': return vk::Backtick;
        }
        return 0;
    }
    if (n == "pageup" || n == "pgup") return vk::PageUp;
    if (n == "pagedown" || n == "pgdn") return vk::PageDown;
    if (n == "home") return vk::Home;
    if (n == "end") return vk::End;
    if (n == "insert") return vk::Insert;
    if (n == "delete") return vk::Delete;
    if (n.size() >= 2 && n[0] == 'f') {
        int f = atoi(n.c_str() + 1);
        if (f >= 1 && f <= 12) return vk::F1 + f - 1;
    }
    return 0;
}

bool ParsePageKeys(const std::string& text, PageKeys& out) {
    std::vector<std::string> parts;
    std::string cur;
    for (char c : text) {
        if (c == ' ' || c == ',' || c == '\t') {
            if (!cur.empty()) parts.push_back(cur);
            cur.clear();
        } else {
            cur += c;
        }
    }
    if (!cur.empty()) parts.push_back(cur);
    if (parts.size() != 2) return false;
    PageKeys k{KeyByName(parts[0]), KeyByName(parts[1])};
    if (!k.prev || !k.next || k.prev == k.next) return false;
    out = k;
    return true;
}

std::string KeyCaption(int key) {
    if ((key >= 'A' && key <= 'Z') || (key >= '0' && key <= '9')) return std::string(1, static_cast<char>(key));
    switch (key) {
        case vk::OpenBracket: return "[";
        case vk::CloseBracket: return "]";
        case vk::Semicolon: return ";";
        case vk::Quote: return "'";
        case vk::Comma: return ",";
        case vk::Period: return ".";
        case vk::Slash: return "/";
        case vk::Minus: return "-";
        case vk::Equals: return "=";
        case vk::Backtick: return "`";
        case vk::PageUp: return "PgUp";
        case vk::PageDown: return "PgDn";
        case vk::Home: return "Home";
        case vk::End: return "End";
        case vk::Insert: return "Ins";
        case vk::Delete: return "Del";
    }
    if (key >= vk::F1 && key < vk::F1 + 12) return "F" + std::to_string(key - vk::F1 + 1);
    return "?";
}

const std::vector<int>& DefaultGameKeys(const std::string& game) {
    // Each game's default PC keyboard layout as its key config screen lists it, a superset kept on the safe side:
    // movement and camera keys, the action keys (attack, guard, roll / dash, jump, interact, item, two-hand, lock-on),
    // the menu keys (confirm, back, the menu, page and tab keys, arrows for item and spell switching), digits and the
    // gesture / quick keys. DSR's were seen in play on 2026-11-05 (E interact / confirm, Q back, Esc the start menu,
    // arrows select, W move: codex-links run 10). Also the Collection's own overlay keys in every game: F1 launcher,
    // F4 codex plate, F7 dump, F9 photo mode.
    static const std::vector<int> common = {
        'W', 'A', 'S', 'D', 'Q', 'E', 'R', 'F', 'G', 'H', 'Z', 'X', 'C', 'V', 'T', 'Y', 'U', 'I', 'O', 'P', 'J',
        'K', 'L', 'M', 'B', 'N', '1', '2', '3', '4', '5', '6', '7', '8', '9', '0', vk::Tab, vk::Space, vk::Shift,
        vk::Control, vk::Alt, vk::Escape, vk::Return, vk::Back, vk::Left, vk::Up, vk::Right, vk::Down,
        vk::F1, vk::F1 + 3, vk::F1 + 6, vk::F1 + 8};
    static const std::vector<int> ds2 = [] {
        auto k = common;
        // DS2's PC layout also uses the numpad-style and page keys for its menu tabs in some versions: kept out.
        k.insert(k.end(), {vk::PageUp, vk::PageDown, vk::Home, vk::End, vk::Insert, vk::Delete});
        return k;
    }();
    if (game == "ds2") return ds2;
    return common;
}

Tabs::Tabs(std::string currentGame) : current_(std::move(currentGame)) { Reset(); }

int Tabs::Home() const {
    auto it = std::find(pages_.begin(), pages_.end(), current_);
    return it == pages_.end() ? 0 : static_cast<int>(it - pages_.begin());
}

void Tabs::Reset() {
    page_ = Home();
    selected_ = -1;
}

void Tabs::Step(int dir) {
    if (dir == 0) return;
    int n = static_cast<int>(pages_.size());
    page_ = ((page_ + (dir > 0 ? 1 : -1)) % n + n) % n;
    selected_ = -1;
}

std::vector<Row> Tabs::Rows(const overlay::Model& model) const {
    std::vector<Row> rows;
    if (NativePage()) return rows;
    std::vector<std::string> areas;
    for (const auto& d : model.Destinations())
        if (d.game == PageGame() && std::find(areas.begin(), areas.end(), d.area) == areas.end()) areas.push_back(d.area);
    for (const auto& area : areas) {
        rows.push_back({true, area, -1});
        for (const auto& d : model.Destinations())
            if (d.game == PageGame() && d.area == area) rows.push_back({false, d.name, d.id});
    }
    return rows;
}

void Tabs::Move(int dir, const overlay::Model& model) {
    std::vector<int> ids;
    for (const auto& r : Rows(model))
        if (!r.header) ids.push_back(r.id);
    if (ids.empty()) { selected_ = -1; return; }
    auto at = std::find(ids.begin(), ids.end(), selected_);
    if (at == ids.end()) { selected_ = ids.front(); return; }
    int i = static_cast<int>(at - ids.begin()) + (dir > 0 ? 1 : dir < 0 ? -1 : 0);
    selected_ = ids[std::clamp(i, 0, static_cast<int>(ids.size()) - 1)];
}

std::vector<std::string> Tabs::Pick(const overlay::Model& model) const {
    if (NativePage() || selected_ < 0) return {};
    for (const auto& r : Rows(model))
        if (!r.header && r.id == selected_) return {"travel", PageGame(), std::to_string(selected_)};
    return {};
}

bool WrongCharacterLoaded(bool crossMode, int sharedSlot, int loadedSlot) {
    return crossMode && sharedSlot >= 0 && sharedSlot <= 9 && loadedSlot >= 0 && loadedSlot <= 9 && loadedSlot != sharedSlot;
}

bool ParsePickSetting(bool selfTestOn, const std::string& raw, PickSetting& out) {
    out = {};
    if (!selfTestOn) return false;
    size_t sp = raw.find(' ');
    std::string target = raw.substr(0, sp);
    if (target != "dsr" && target != "ds2" && target != "ds3") return false;
    if (sp == std::string::npos) return false;
    std::vector<int> ids;
    std::string rest = raw.substr(sp + 1);
    size_t p = 0;
    while (p <= rest.size()) {
        size_t q = rest.find(',', p);
        std::string part = rest.substr(p, q == std::string::npos ? std::string::npos : q - p);
        size_t a = part.find_first_not_of(' '), b = part.find_last_not_of(' ');
        if (a != std::string::npos) {
            part = part.substr(a, b - a + 1);
            bool digits = !part.empty();
            for (char c : part) digits = digits && c >= '0' && c <= '9';
            if (!digits) return false;
            ids.push_back(std::stoi(part));
        }
        if (q == std::string::npos) break;
        p = q + 1;
    }
    if (ids.empty()) return false;
    out.target = target;
    out.ids = ids;
    return true;
}

}  // namespace travel_tabs
}  // namespace autoboot
