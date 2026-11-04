#pragma once
// The performance HUD's numbers, kept apart from Windows and ImGui so they can be tested anywhere
// (test/perfhud_stats_test.cpp).
#include <cstddef>
#include <vector>

namespace autoboot {
namespace perfhud {

// The last few seconds of frame times (ms), newest last; Present to Present on the render thread.
class FrameTimes {
public:
    explicit FrameTimes(size_t capacity = 2048) : m_ring(capacity, 0.0) {}

    void Add(double ms);
    // Frames recorded so far, up to the capacity.
    size_t Count() const { return m_count; }
    // The i-th newest frame time (0 = newest); i < Count().
    double Newest(size_t i) const;
    void Clear() { m_count = 0; m_next = 0; }

private:
    std::vector<double> m_ring;
    size_t m_next = 0, m_count = 0;
};

struct Stats {
    double fps = 0;          // frames over the last second / that second
    double frameMs = 0;      // mean frame time over the last second
    double low1Fps = 0;      // "1% low": 1000 / mean of the slowest 1% of frame times over the window
    size_t frames = 0;       // frames inside the window
};

// fpsWindowMs: the span the average FPS and frame time cover (1000). lowWindowMs: the span the
// 1% low covers (5000), so one hitch stays visible for a few seconds as on other frame counters.
Stats Compute(const FrameTimes& times, double fpsWindowMs = 1000, double lowWindowMs = 5000);

}  // namespace perfhud
}  // namespace autoboot
