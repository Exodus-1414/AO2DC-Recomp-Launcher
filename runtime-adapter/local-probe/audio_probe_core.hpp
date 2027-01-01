#pragma once
#include <array>
#include <cstdint>
#include <cstddef>

namespace ao2dc_local_probe {
struct Record {
    std::uint64_t hash;
    std::uint32_t elapsed_ms, context, rate, bytes;
    bool stereo;
};
// No audio samples or game memory; bounded metadata only.
class Capture {
public:
    static constexpr std::size_t limit = 8192;
    static constexpr std::uint64_t duration_ms = 5000;
    std::array<Record, limit> records{};
    std::size_t count = 0;
    bool active = false, truncated = false;
    std::uint64_t start = 0;
    void begin(std::uint64_t tick) noexcept {
        start = tick; count = 0; active = true; truncated = false;
    }
    bool expired(std::uint64_t tick) const noexcept {
        return active && tick - start >= duration_ms;
    }
    void observe(std::uint64_t tick, std::uint64_t hash, std::uint32_t context,
                 std::uint32_t rate, bool stereo, std::uint32_t bytes) noexcept {
        if (!active || expired(tick) || !bytes) return;
        if (count == limit) { truncated = true; return; }
        records[count++] = {hash, static_cast<std::uint32_t>(tick-start), context, rate, bytes, stereo};
    }
};
}
