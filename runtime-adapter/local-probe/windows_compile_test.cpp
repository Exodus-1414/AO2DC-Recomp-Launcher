#include "ao2dc_local_audio_probe.hpp"
#include <string_view>
#include <thread>
#include <chrono>
int main(int argc, char** argv) {
    ao2dc_local_probe::Observe(1, 2, 3, false, 4);
    if (argc==2 && std::string_view(argv[1])=="--wait")
        std::this_thread::sleep_for(std::chrono::seconds(9));
}
