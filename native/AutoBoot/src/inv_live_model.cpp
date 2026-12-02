#include "inv_live_model.h"

#include <cstdio>

namespace autoboot {
namespace inv_live {

std::string Record(const Item& item) {
    char b[64];
    snprintf(b, sizeof b, "%c:%x:%u:%u:%u", item.box ? 'b' : 'h', item.type & 0xF, item.id, item.qty, item.extra);
    return b;
}

std::vector<std::vector<std::string>> Messages(const char* game, uint32_t seq, const std::vector<Item>& items,
                                               bool boxKnown, size_t perLine) {
    if (perLine == 0) perLine = 1;
    std::string g = game, s = std::to_string(seq);
    std::vector<std::vector<std::string>> out;
    out.push_back({"inv_begin", g, s, std::to_string(items.size()), boxKnown ? "1" : "0"});
    for (size_t at = 0; at < items.size(); at += perLine) {
        std::string line;
        for (size_t k = at; k < items.size() && k < at + perLine; k++) {
            if (k != at) line += ',';
            line += Record(items[k]);
        }
        out.push_back({"inv", g, s, line});
    }
    out.push_back({"inv_end", g, s});
    return out;
}

uint64_t Hash(const std::vector<Item>& items, bool boxKnown) {
    uint64_t h = 1469598103934665603ull;
    auto mix = [&](uint32_t v) {
        for (int k = 0; k < 4; k++) {
            h ^= (v >> (8 * k)) & 0xFF;
            h *= 1099511628211ull;
        }
    };
    mix(boxKnown ? 1 : 0);
    mix(static_cast<uint32_t>(items.size()));
    for (const auto& i : items) {
        mix((i.box ? 0x100u : 0u) | i.type);
        mix(i.id);
        mix(i.qty);
        mix(i.extra);
    }
    return h;
}

}  // namespace inv_live
}  // namespace autoboot
