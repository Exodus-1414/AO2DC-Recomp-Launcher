// Original, opt-in host bootstrap for a cooperating native executable.
// No game callbacks are registered: unknown session, zero cheat capabilities.
#include "bridge_windows.hpp"
#ifdef _WIN32
#include <thread>
namespace {
struct NativeHost {
    std::jthread worker;
    NativeHost() {
        if (GetEnvironmentVariableW(L"AO2DC_BRIDGE_PIPE", nullptr, 0) == 0 ||
            GetEnvironmentVariableW(L"AO2DC_BRIDGE_TOKEN", nullptr, 0) == 0) return;
        try {
            worker = std::jthread([](std::stop_token stop) {
                ao2dc_bridge::policy policy;
                ao2dc_bridge::transport transport(policy);
                try {
                    if (!transport.connect()) return;
                    while (!stop.stop_requested() && transport.poll())
                        std::this_thread::sleep_for(std::chrono::milliseconds(250));
                } catch (...) { transport.close(); }
            });
        } catch (...) { /* An unavailable bridge must not prevent the game starting. */ }
    }
};
NativeHost native_host;
}
#endif
