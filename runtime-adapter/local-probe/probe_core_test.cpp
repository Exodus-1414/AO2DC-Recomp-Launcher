#include "audio_probe_core.hpp"
#include <cassert>
int main() {
    using namespace ao2dc_local_probe;
    Capture c;
    c.observe(10, 42, 1, 2, false, 128);
    assert(c.count == 0);
    c.begin(100);
    c.observe(101, 0xffffffffffffffffULL, 7, 2, true, 9);
    assert(c.count == 1 && c.records[0].elapsed_ms == 1 && c.records[0].context == 7);
    c.observe(102, 42, 1, 2, false, 0);
    assert(c.count == 1);
    for (std::size_t i=0;i<Capture::limit;i++) c.observe(103, 1, 2, 3, false, 4);
    assert(c.count == Capture::limit && c.truncated);
    assert(c.expired(5100));
    c.observe(5100, 100, 0, 0, false, 1);
    assert(c.count == Capture::limit);
    c.begin(5200);
    assert(!c.truncated && c.count == 0 && !c.expired(5201));
}
