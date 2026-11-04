#include "perfhud_stats.h"

#include <algorithm>
#include <functional>

namespace autoboot {
namespace perfhud {

void FrameTimes::Add(double ms) {
    if (m_ring.empty()) return;
    m_ring[m_next] = ms;
    m_next = (m_next + 1) % m_ring.size();
    if (m_count < m_ring.size()) m_count++;
}

double FrameTimes::Newest(size_t i) const {
    size_t n = m_ring.size();
    return m_ring[(m_next + n - 1 - (i % n)) % n];
}

Stats Compute(const FrameTimes& times, double fpsWindowMs, double lowWindowMs) {
    Stats s;
    double span = 0, fpsSpan = 0;
    size_t fpsFrames = 0;
    std::vector<double> window;
    window.reserve(times.Count());
    for (size_t i = 0; i < times.Count(); i++) {
        double ms = times.Newest(i);
        if (ms <= 0) continue;
        if (span >= lowWindowMs) break;
        span += ms;
        window.push_back(ms);
        if (fpsSpan < fpsWindowMs) {
            fpsSpan += ms;
            fpsFrames++;
        }
    }
    s.frames = window.size();
    if (fpsFrames == 0 || fpsSpan <= 0) return s;
    s.fps = fpsFrames * 1000.0 / fpsSpan;
    s.frameMs = fpsSpan / fpsFrames;
    // The slowest 1% (at least one frame), averaged.
    size_t worst = std::max<size_t>(1, window.size() / 100);
    std::nth_element(window.begin(), window.begin() + static_cast<std::ptrdiff_t>(worst - 1), window.end(),
                     std::greater<double>());
    double sum = 0;
    for (size_t i = 0; i < worst; i++) sum += window[i];
    double worstMs = sum / worst;
    s.low1Fps = worstMs > 0 ? 1000.0 / worstMs : 0;
    if (s.low1Fps > s.fps) s.low1Fps = s.fps;  // a 1% low above the average reads as wrong; it only happens on tiny windows
    return s;
}

}  // namespace perfhud
}  // namespace autoboot
