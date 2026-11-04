#include "overlay_model.h"

#include <cstdlib>

namespace autoboot {
namespace overlay {

static int ToInt(const std::string& s, int fallback = 0) {
    if (s.empty()) return fallback;
    char* end = nullptr;
    long v = strtol(s.c_str(), &end, 10);
    return end && *end == '\0' ? static_cast<int>(v) : fallback;
}

AnimRanges AnimRanges::Parse(const std::string& text) {
    AnimRanges out;
    size_t start = 0;
    while (start <= text.size()) {
        size_t comma = text.find(',', start);
        if (comma == std::string::npos) comma = text.size();
        std::string item = text.substr(start, comma - start);
        while (!item.empty() && item.front() == ' ') item.erase(item.begin());
        while (!item.empty() && item.back() == ' ') item.pop_back();
        size_t dash = item.find('-', 1);
        if (!item.empty()) {
            int lo = ToInt(dash == std::string::npos ? item : item.substr(0, dash), -1);
            int hi = dash == std::string::npos ? lo : ToInt(item.substr(dash + 1), -1);
            if (lo >= 0 && hi >= lo) out.ranges.emplace_back(lo, hi);
        }
        start = comma + 1;
    }
    return out;
}

bool AnimRanges::Contains(int anim) const {
    for (auto& r : ranges)
        if (anim >= r.first && anim <= r.second) return true;
    return false;
}

bool RestTracker::Update(int anim, uint64_t nowMs) {
    bool seated = anim >= 0 && ranges_.Contains(anim);
    if (seated) {
        lastSeatedMs_ = nowMs;
        if (!resting_) return resting_ = true;
        return false;
    }
    if (resting_ && nowMs - lastSeatedMs_ >= leaveMs_) {
        resting_ = false;
        return true;
    }
    return false;
}

const char* GameTitle(const std::string& game) {
    if (game == "ds3") return "Dark Souls III";
    if (game == "ds2") return "Dark Souls II: Scholar of the First Sin";
    if (game == "dsr") return "Dark Souls Remastered";
    return "Unknown game";
}

const char* GameShortTitle(const std::string& game) {
    if (game == "ds2") return "Dark Souls II";
    return GameTitle(game);
}

void Model::Apply(const std::vector<std::string>& m) {
    if (m.empty()) return;
    const std::string& verb = m[0];
    auto at = [&](size_t i) -> std::string { return i < m.size() ? m[i] : std::string(); };
    if (verb == "dest_begin") {
        incoming_.clear();
        receiving_ = true;
    } else if (verb == "dest" && receiving_) {
        Destination d;
        d.game = at(1);
        d.id = ToInt(at(2));
        d.name = at(3);
        d.area = at(4);
        d.tier = ToInt(at(5));
        // Id 0 is a real bonfire (DS3 BonfireWarpParam row 0: Firelink Shrine); only a missing id is dropped.
        if (!d.game.empty() && !at(2).empty() && d.id >= 0) incoming_.push_back(d);
    } else if (verb == "dest_end" && receiving_) {
        destinations_.swap(incoming_);
        incoming_.clear();
        receiving_ = false;
    } else if (verb == "character") {
        character_ = Character{};
        character_.known = true;
        character_.name = at(1);
        character_.level = ToInt(at(2));
        character_.tier = ToInt(at(3));
        for (size_t i = 4; i < m.size(); i++) character_.lines.push_back(m[i]);
    } else if (verb == "quitout") {
        quitRequested_ = true;
    } else if (verb == "toast") {
        toast_ = at(1);
    } else if (verb == "launcher") {
        launcherPid_ = static_cast<unsigned long>(ToInt(at(1)));
        launcherOverlay_ = false;
        std::string caps = "," + at(2) + ",";
        launcherOverlay_ = launcherPid_ && caps.find(",overlay,") != std::string::npos;
    } else if (verb == "overlay_close") {
        closeRequested_ = true;
    }
}

std::vector<GameGroup> Model::Grouped() const {
    std::vector<std::string> order = {currentGame_};
    for (const char* g : {"ds3", "ds2", "dsr"})
        if (currentGame_ != g) order.push_back(g);
    std::vector<GameGroup> out;
    for (auto& game : order) {
        GameGroup group;
        group.game = game;
        group.current = game == currentGame_;
        for (auto& d : destinations_) {
            if (d.game != game) continue;
            AreaGroup* area = nullptr;
            for (auto& a : group.areas)
                if (a.area == d.area) area = &a;
            if (!area) {
                group.areas.push_back(AreaGroup{d.area, d.tier, {}});
                area = &group.areas.back();
            }
            area->bonfires.push_back(&d);
        }
        if (group.current || !group.areas.empty()) out.push_back(std::move(group));
    }
    return out;
}

bool Model::TakeQuitRequest() {
    bool q = quitRequested_;
    quitRequested_ = false;
    return q;
}

bool Model::TakeCloseRequest() {
    bool c = closeRequested_;
    closeRequested_ = false;
    return c;
}

std::string Model::TakeToast() {
    std::string t;
    t.swap(toast_);
    return t;
}

}  // namespace overlay
}  // namespace autoboot
