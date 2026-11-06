// The death recap card (deathrecap.h): drawn with the ImGui draw list only, so it never takes input or focus, in the
// launcher's look (overlay.cpp ApplyStyle: warm near-black panel, bone text, gold rules, the world's ember).
#include <algorithm>
#include <cmath>
#include <cstdio>
#include <string>

#include "deathrecap.h"
#include "imgui.h"

namespace autoboot {
namespace deathrecap {

static const unsigned kText = 0xD8D0C0, kDim = 0x8F8676, kBone = 0xE8DCC4, kGold = 0xC9A55C, kBlood = 0xB8382C;

static unsigned Ember(const char* game) {
    std::string g = game ? game : "";
    if (g == "ds2") return 0xFFAD55;
    if (g == "dsr") return 0xFF7A30;
    return 0xFF8A3C;
}

static ImU32 Col(unsigned rgb, float a) {
    return IM_COL32((rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF, static_cast<int>(std::clamp(a, 0.0f, 1.0f) * 255));
}

static std::string Thousands(int v) {
    std::string s = std::to_string(v < 0 ? -v : v);
    for (int i = static_cast<int>(s.size()) - 3; i > 0; i -= 3) s.insert(static_cast<size_t>(i), ",");
    return v < 0 ? "-" + s : s;
}

static std::string Seconds(uint64_t ms) {
    char b[32];
    if (ms < 10000) snprintf(b, sizeof(b), "%.1f s", ms / 1000.0);
    else snprintf(b, sizeof(b), "%llu s", static_cast<unsigned long long>((ms + 500) / 1000));
    return b;
}

// Text that fits: cut with an ellipsis to width w.
static std::string Fit(ImFont* f, float size, std::string s, float w) {
    if (f->CalcTextSizeA(size, 1e9f, 0, s.c_str()).x <= w) return s;
    while (s.size() > 1 && f->CalcTextSizeA(size, 1e9f, 0, (s + "...").c_str()).x > w) s.pop_back();
    return s + "...";
}

static void Rule(ImDrawList* dl, float x0, float x1, float y, float a) {
    float mid = (x0 + x1) * 0.5f;
    dl->AddRectFilledMultiColor(ImVec2(x0, y), ImVec2(mid - 7, y + 1), Col(kGold, 0), Col(kGold, 0.45f * a), Col(kGold, 0.45f * a), Col(kGold, 0));
    dl->AddRectFilledMultiColor(ImVec2(mid + 7, y), ImVec2(x1, y + 1), Col(kGold, 0.45f * a), Col(kGold, 0), Col(kGold, 0), Col(kGold, 0.45f * a));
    dl->AddQuadFilled(ImVec2(mid, y - 3.5f), ImVec2(mid + 3.5f, y + 0.5f), ImVec2(mid, y + 4.5f), ImVec2(mid - 3.5f, y + 0.5f), Col(kGold, a));
}

void DrawCard(const Recap& r, const char* game, float alpha, ImFont* titleFont, ImFont* bodyFont, float top) {
    if (alpha <= 0.001f) return;
    ImGuiIO& io = ImGui::GetIO();
    ImFont* body = bodyFont ? bodyFont : ImGui::GetFont();
    ImFont* title = titleFont ? titleFont : body;
    const float s = io.DisplaySize.y / 1080.0f;
    const float W = 392 * s, pad = 20 * s;
    const float x0 = io.DisplaySize.x - W - 28 * s;
    float y0 = top > 0 ? top + 14 * s : io.DisplaySize.y * 0.16f;
    const unsigned ember = Ember(game);
    // Slide in from the right as it fades in.
    const float slide = (1 - alpha) * 18 * s;
    const float L = x0 + pad + slide, R = x0 + W - pad + slide;
    ImDrawList* dl = ImGui::GetForegroundDrawList();

    // Sizes at 1080p; the fonts were loaded at the screen's scale (overlay.cpp LoadFonts).
    const float tSmall = 15 * s, tTitle = 26 * s, tBody = 20 * s, tNum = 30 * s, tCap = 13 * s;

    // Measure first: the panel's height follows its content. A long killer name gets a line of its own under "Slain by".
    const bool hasHits = !r.hits.empty();
    const float byW = body->CalcTextSizeA(tBody, 1e9f, 0, "Slain by ").x;
    const float tagW = r.killerIsBoss ? title->CalcTextSizeA(tCap, 1e9f, 0, "BOSS").x + 20 * s : 0;
    const bool twoLine = !r.killer.empty() && byW + title->CalcTextSizeA(tTitle, 1e9f, 0, r.killer.c_str()).x + tagW > (W - 2 * pad);
    const size_t rows = std::min<size_t>(r.hits.size(), 6);
    float h = pad + tSmall + 12 * s       // header
              + 10 * s + tTitle + 6 * s    // killer / cause
              + (r.killer.empty() ? 0 : tBody + 4 * s)
              + (twoLine ? tBody + 2 * s : 0)
              + 14 * s + tCap + 4 * s + tNum + 10 * s  // stat row
              + tBody + 2 * s              // detail line
              + (r.trace.size() >= 2 ? 12 * s + 58 * s : 0)
              + (hasHits ? 14 * s + tCap + 6 * s + rows * (tBody + 6 * s) : 0)
              + (r.killer.empty() ? 0 : 8 * s + tCap)
              + pad;

    // Panel: warm near-black, a thin gold border, the ember along the left edge.
    ImVec2 a(x0 + slide, y0), b(x0 + W + slide, y0 + h);
    dl->AddRectFilled(ImVec2(a.x + 6 * s, a.y + 8 * s), ImVec2(b.x + 6 * s, b.y + 8 * s), IM_COL32(0, 0, 0, static_cast<int>(70 * alpha)), 3 * s);
    dl->AddRectFilled(a, b, IM_COL32(16, 14, 11, static_cast<int>(222 * alpha)), 2 * s);
    dl->AddRect(a, b, Col(0xD9B880, 0.18f * alpha), 2 * s);
    dl->AddRectFilledMultiColor(a, ImVec2(a.x + 3 * s, b.y), Col(kBlood, alpha), Col(kBlood, alpha), Col(kBlood, 0.15f * alpha), Col(kBlood, 0.15f * alpha));

    float y = y0 + pad;
    // Header: DEATH RECAP .......... DEATH 3
    dl->AddText(title, tSmall, ImVec2(L, y), Col(kGold, alpha), "DEATH RECAP");
    if (r.deaths > 0) {
        std::string n = "DEATH " + std::to_string(r.deaths) + " THIS SESSION";
        float w = title->CalcTextSizeA(tCap, 1e9f, 0, n.c_str()).x;
        dl->AddText(title, tCap, ImVec2(R - w, y + (tSmall - tCap) * 0.5f), Col(kDim, alpha), n.c_str());
    }
    y += tSmall + 12 * s;
    Rule(dl, L, R, y, alpha);
    y += 10 * s;

    // The killer, or how it ended when no foe is known.
    if (!r.killer.empty()) {
        float nameX = L + byW;
        if (twoLine) {
            dl->AddText(body, tBody, ImVec2(L, y), Col(kDim, alpha), "Slain by");
            y += tBody + 2 * s;
            nameX = L;
        } else {
            dl->AddText(body, tBody, ImVec2(L, y + (tTitle - tBody) * 0.75f), Col(kDim, alpha), "Slain by ");
        }
        // On its own line a long name steps down a little before it is cut.
        float ts = tTitle;
        while (twoLine && ts > 19 * s && title->CalcTextSizeA(ts, 1e9f, 0, r.killer.c_str()).x > R - nameX - tagW) ts -= 1 * s;
        std::string name = Fit(title, ts, r.killer, R - nameX - tagW);
        dl->AddText(title, ts, ImVec2(nameX, y + (tTitle - ts) * 0.6f), Col(r.killerIsBoss ? ember : kBone, alpha), name.c_str());
        if (r.killerIsBoss) {
            float nx = nameX + title->CalcTextSizeA(ts, 1e9f, 0, name.c_str()).x + 10 * s;
            float tw = title->CalcTextSizeA(tCap, 1e9f, 0, "BOSS").x;
            ImVec2 ta(nx, y + tTitle * 0.5f - tCap * 0.5f - 3 * s), tb(nx + tw + 10 * s, y + tTitle * 0.5f + tCap * 0.5f + 3 * s);
            dl->AddRect(ta, tb, Col(ember, 0.8f * alpha), 1.5f * s);
            dl->AddText(title, tCap, ImVec2(ta.x + 5 * s, ta.y + 3 * s), Col(ember, alpha), "BOSS");
        }
        y += tTitle + 6 * s;
        dl->AddText(body, tBody, ImVec2(L, y), Col(kText, 0.85f * alpha), CauseText(r.cause));
        y += tBody + 4 * s;
    } else {
        dl->AddText(title, tTitle * 0.92f, ImVec2(L, y), Col(kBone, alpha), Fit(title, tTitle * 0.92f, CauseText(r.cause), R - L).c_str());
        y += tTitle + 6 * s;
    }

    // Stats: DAMAGE TAKEN | HITS | FINAL BLOW
    y += 14 * s;
    struct Stat { const char* cap; std::string value; unsigned col; };
    Stat stats[3] = {{"DAMAGE TAKEN", Thousands(r.total), kBone},
                     {"HITS", std::to_string(r.hitCount), kBone},
                     {"FINAL BLOW", r.finalBlow > 0 ? Thousands(r.finalBlow) : "-", ember}};
    float colW = (R - L) / 3;
    for (int i = 0; i < 3; i++) {
        float cx = L + colW * i;
        if (i > 0) dl->AddRectFilled(ImVec2(cx - 1, y + 2 * s), ImVec2(cx, y + tCap + tNum), Col(0xD9B880, 0.14f * alpha));
        float ix = cx + (i > 0 ? 12 * s : 0);
        dl->AddText(title, tCap, ImVec2(ix, y), Col(kDim, alpha), stats[i].cap);
        dl->AddText(title, tNum, ImVec2(ix, y + tCap + 4 * s), Col(stats[i].col, alpha), stats[i].value.c_str());
    }
    y += tCap + 4 * s + tNum + 10 * s;

    // Detail: the biggest hit, and how long the fight lasted.
    {
        std::string d;
        if (r.biggest > 0 && r.maxHp > 0) d = "Biggest hit " + Thousands(r.biggest) + " (" + std::to_string((r.biggest * 100 + r.maxHp / 2) / r.maxHp) + "% of max HP)";
        if (r.fightMs > 0) d += (d.empty() ? "" : "  ·  ") + std::string(r.fromFull ? "full HP to death in " : "fight lasted ") + Seconds(r.fightMs);
        if (d.empty()) d = r.maxHp > 0 ? "Max HP " + Thousands(r.maxHp) : "";
        dl->AddText(body, tBody * 0.9f, ImVec2(L, y), Col(kDim, alpha), Fit(body, tBody * 0.9f, d, R - L).c_str());
        y += tBody + 2 * s;
    }

    // HP over the fight: a line on a faint grid, the area under it in blood, a tick at each hit.
    if (r.trace.size() >= 2 && r.maxHp > 0) {
        y += 12 * s;
        const float gh = 58 * s;
        uint64_t t0 = r.trace.front().at, t1 = std::max<uint64_t>(r.diedAt, r.trace.back().at);
        if (t1 <= t0) t1 = t0 + 1;
        auto X = [&](uint64_t t) { return L + (R - L) * static_cast<float>(t - t0) / static_cast<float>(t1 - t0); };
        auto Y = [&](int hp) { return y + gh - gh * std::clamp(hp / static_cast<float>(r.maxHp), 0.0f, 1.0f); };
        dl->AddRectFilled(ImVec2(L, y), ImVec2(R, y + gh), IM_COL32(0, 0, 0, static_cast<int>(70 * alpha)));
        for (int q = 1; q < 4; q++) dl->AddLine(ImVec2(L, y + gh * q / 4), ImVec2(R, y + gh * q / 4), Col(kGold, 0.07f * alpha));
        // Steps: HP holds until the next sample.
        ImVec2 prev(X(r.trace[0].at), Y(r.trace[0].hp));
        for (size_t i = 1; i < r.trace.size(); i++) {
            float x = X(r.trace[i].at), yy = Y(r.trace[i].hp);
            dl->AddRectFilledMultiColor(ImVec2(prev.x, prev.y), ImVec2(x, y + gh), Col(kBlood, 0.42f * alpha), Col(kBlood, 0.42f * alpha), Col(kBlood, 0.05f * alpha), Col(kBlood, 0.05f * alpha));
            dl->AddLine(prev, ImVec2(x, prev.y), Col(kBone, 0.9f * alpha), 1.6f * s);
            dl->AddLine(ImVec2(x, prev.y), ImVec2(x, yy), Col(kBone, 0.9f * alpha), 1.6f * s);
            prev = ImVec2(x, yy);
        }
        dl->AddLine(prev, ImVec2(X(t1), Y(0)), Col(kBone, 0.9f * alpha), 1.6f * s);
        for (const auto& hit : r.hits) {
            if (hit.at < t0) continue;
            float x = X(hit.at);
            dl->AddLine(ImVec2(x, y + gh - 5 * s), ImVec2(x, y + gh), Col(ember, 0.9f * alpha), 2 * s);
        }
        // Death: a small ember diamond at zero.
        float dx = X(r.diedAt), dy = y + gh;
        dl->AddQuadFilled(ImVec2(dx, dy - 5 * s), ImVec2(dx + 5 * s, dy), ImVec2(dx, dy + 5 * s), ImVec2(dx - 5 * s, dy), Col(ember, alpha));
        y += gh;
    }

    // The last hits, newest first: amount, a bar against max HP, and when.
    if (hasHits) {
        y += 14 * s;
        dl->AddText(title, tCap, ImVec2(L, y), Col(kDim, alpha), "LAST HITS");
        y += tCap + 6 * s;
        const float numW = 64 * s, whenW = 96 * s;
        for (size_t k = 0; k < rows; k++) {
            const Hit& hit = r.hits[r.hits.size() - 1 - k];
            bool last = k == 0;
            std::string amount = "-" + Thousands(hit.amount);
            dl->AddText(body, tBody, ImVec2(L, y), Col(last ? ember : kText, alpha), amount.c_str());
            float bx0 = L + numW, bx1 = R - whenW, by = y + tBody * 0.5f - 3 * s;
            float frac = r.maxHp > 0 ? std::clamp(hit.amount / static_cast<float>(r.maxHp), 0.0f, 1.0f) : 0;
            dl->AddRectFilled(ImVec2(bx0, by), ImVec2(bx1, by + 6 * s), Col(0xD9B880, 0.08f * alpha), 1 * s);
            dl->AddRectFilled(ImVec2(bx0, by), ImVec2(bx0 + std::max(2 * s, (bx1 - bx0) * frac), by + 6 * s), Col(last ? ember : kBlood, 0.9f * alpha), 1 * s);
            std::string when = last && r.diedAt - hit.at < 100 ? "final blow" : Seconds(r.diedAt - hit.at) + " before";
            float ww = body->CalcTextSizeA(tBody * 0.9f, 1e9f, 0, when.c_str()).x;
            dl->AddText(body, tBody * 0.9f, ImVec2(R - ww, y + tBody * 0.05f), Col(kDim, alpha), when.c_str());
            y += tBody + 6 * s;
        }
    }

    if (!r.killer.empty()) {
        y += 8 * s;
        dl->AddText(body, tCap * 1.1f, ImVec2(L, y), Col(kDim, 0.75f * alpha), "Named from the nearest foe where you fell");
    }
}

}  // namespace deathrecap
}  // namespace autoboot
