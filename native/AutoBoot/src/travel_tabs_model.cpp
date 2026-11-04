#include "travel_tabs_model.h"

#include <algorithm>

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

}  // namespace travel_tabs
}  // namespace autoboot
