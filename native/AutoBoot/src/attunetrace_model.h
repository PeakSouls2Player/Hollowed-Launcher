#pragma once
// attunetrace_model: pure helpers of the [trace] attune unit (attunetrace.h), testable without a game.
#include <cstddef>
#include <cstdint>
#include <optional>
#include <vector>

namespace autoboot {
namespace attunetrace {

// A PARAM file as it sits in memory (SoulsFormats PARAM, DSR's 64-bit layout and the 32-bit one): the param type string
// (e.g. "MAGIC_PARAM_ST") at file + typeOffset, a row table of entries { id, ..., dataOffset } from file + tableOffset with
// a fixed stride. Found from the type string's address by trying the known layouts and checking that the ids rise.
struct ParamLayout {
    size_t typeOffset;    // where the type string sits in the file
    size_t tableOffset;   // first row entry
    size_t stride;        // bytes per row entry
    size_t dataField;     // offset of the data offset inside an entry
    bool data64;          // data offset is a u64
};

const std::vector<ParamLayout>& KnownLayouts();

// Given the bytes from the param file start (as read from memory, at least table + rows), the layout that gives `rows`
// rising ids from the table start, or nullopt.
std::optional<ParamLayout> DetectLayout(const uint8_t* file, size_t size, int minRows = 8);

// The entry index of row `id` in a detected table, or -1 (linear: tables are small).
int FindRow(const uint8_t* file, size_t size, const ParamLayout& layout, uint32_t id);

// The data offset (from the file start) of entry `index`.
uint64_t DataOffset(const uint8_t* file, size_t size, const ParamLayout& layout, int index);

// An inventory record as in the save and in memory (DSCollection DsrSaveLayout): 28 bytes, u32 type (0x40000000 = goods),
// u32 id, u32 quantity, u32 order (low 12 bits = the record index), u32 exists (1), u32 durability, u32 last.
// Returns every offset in `buf` where a goods record of `id` with exists = 1 starts.
std::vector<size_t> FindGoodsRecords(const uint8_t* buf, size_t size, uint32_t id);

// A static address for the log: the module-relative address on DSR's preferred base 0x140000000.
inline uint64_t StaticAddress(uint64_t address, uint64_t moduleBase, uint64_t moduleSize) {
    return address >= moduleBase && address < moduleBase + moduleSize ? address - moduleBase + 0x140000000ull : 0;
}

}  // namespace attunetrace
}  // namespace autoboot
