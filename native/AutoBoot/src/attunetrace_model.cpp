#include "attunetrace_model.h"

#include <cstring>

namespace autoboot {
namespace attunetrace {
namespace {

uint32_t U32(const uint8_t* p) { uint32_t v; std::memcpy(&v, p, 4); return v; }
uint64_t U64(const uint8_t* p) { uint64_t v; std::memcpy(&v, p, 8); return v; }

}  // namespace

const std::vector<ParamLayout>& KnownLayouts() {
    // SoulsFormats PARAM: the 0x20-byte type field at 0xC; DSR (DS1R) has 64-bit offsets: header 0x40, entries
    // { s32 id, pad 4, s64 dataOffset, s64 nameOffset } = 0x18. DS1 PTDE (32-bit): header 0x30, entries { id, data, name } = 0xC.
    static const std::vector<ParamLayout> layouts = {
        {0x0C, 0x40, 0x18, 0x08, true},
        {0x0C, 0x30, 0x0C, 0x04, false},
        {0x0C, 0x30, 0x18, 0x08, true},
        {0x0C, 0x40, 0x0C, 0x04, false},
    };
    return layouts;
}

std::optional<ParamLayout> DetectLayout(const uint8_t* file, size_t size, int minRows) {
    for (const auto& l : KnownLayouts()) {
        size_t need = l.tableOffset + l.stride * static_cast<size_t>(minRows);
        if (size < need) continue;
        bool ok = true;
        uint32_t prev = 0;
        uint64_t prevData = 0;
        for (int r = 0; r < minRows && ok; ++r) {
            const uint8_t* e = file + l.tableOffset + l.stride * r;
            uint32_t id = U32(e);
            uint64_t data = l.data64 ? U64(e + l.dataField) : U32(e + l.dataField);
            if (r > 0 && (id <= prev || data <= prevData)) ok = false;
            if (data < l.tableOffset || data > (1ull << 30)) ok = false;
            prev = id;
            prevData = data;
        }
        if (ok) return l;
    }
    return std::nullopt;
}

int FindRow(const uint8_t* file, size_t size, const ParamLayout& l, uint32_t id) {
    for (size_t at = l.tableOffset, i = 0; at + l.stride <= size; at += l.stride, ++i) {
        uint32_t v = U32(file + at);
        if (v == id) return static_cast<int>(i);
        if (i > 0 && v < U32(file + at - l.stride)) break;  // past the (sorted) table
    }
    return -1;
}

uint64_t DataOffset(const uint8_t* file, size_t size, const ParamLayout& l, int index) {
    size_t at = l.tableOffset + l.stride * static_cast<size_t>(index) + l.dataField;
    if (index < 0 || at + (l.data64 ? 8 : 4) > size) return 0;
    return l.data64 ? U64(file + at) : U32(file + at);
}

std::vector<size_t> FindGoodsRecords(const uint8_t* buf, size_t size, uint32_t id) {
    std::vector<size_t> out;
    for (size_t at = 0; at + 28 <= size; at += 4) {
        if (U32(buf + at) != 0x40000000u || U32(buf + at + 4) != id) continue;
        uint32_t qty = U32(buf + at + 8), exists = U32(buf + at + 16);
        if (qty >= 1 && qty <= 999 && exists == 1) out.push_back(at);
    }
    return out;
}

}  // namespace attunetrace
}  // namespace autoboot
