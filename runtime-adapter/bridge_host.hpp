// Original source-only host interface for a cooperating, licensed native application.
// No game code, injection, process memory access or automatic hooks.
#pragma once
#include <array>
#include <chrono>
#include <cstdint>
#include <mutex>

namespace ao2dc_bridge {
enum class mode : std::uint32_t { unknown, online, solo, local_coop };
enum class feature : std::uint32_t { damage=1, ammo=2, purchases=4, special=8,
    reload_wait=16, recoil=32, sprint_cost=64, cooldown=128 };
constexpr std::uint32_t all=255;
constexpr bool offline(mode m){return m==mode::solo||m==mode::local_coop;}
constexpr bool valid(std::uint32_t f){return f && !(f&(f-1)) && !(f&~all);}
struct status { std::uint64_t epoch;mode session;std::uint32_t supported,active; };

class policy {
    using clock=std::chrono::steady_clock;
    std::mutex mutex_;
    std::uint64_t epoch_=1;
    mode mode_=mode::unknown;
    std::uint32_t caps_=0,active_=0;
    clock::time_point until_{};
    void expire(){if(clock::now()>=until_)active_=0;}
public:
    // Call on every real session transition, including reconnect or unknown.
    // Capability bits MUST correspond to verified, already-connected callbacks.
    std::uint64_t begin(mode m,std::uint32_t supported) {
        std::scoped_lock lock(mutex_);
        if(++epoch_==0)++epoch_;
        mode_=m;caps_=supported&all;active_=0;until_={};return epoch_;
    }
    status current() {
        std::scoped_lock lock(mutex_);expire();return {epoch_,mode_,caps_,active_};
    }
    bool accept(std::uint64_t epoch,std::uint32_t requested) {
        std::scoped_lock lock(mutex_);
        if(epoch!=epoch_||!offline(mode_)||(requested&~caps_)){
            active_=0;until_={};return false;
        }
        active_=requested;until_=clock::now()+std::chrono::milliseconds(1500);return true;
    }
    void disconnected(){std::scoped_lock lock(mutex_);active_=0;until_={};}
    // Call only from a legitimate native event hook. Host must independently
    // confirm current session/local player for EVERY operation, and synchronize
    // the check with actual event application.
    int adjust(feature f,int amount,std::uint64_t epoch,mode observed,bool local) {
        std::scoped_lock lock(mutex_);expire();
        auto bit=static_cast<std::uint32_t>(f);
        return amount>0&&epoch==epoch_&&local&&observed==mode_&&offline(observed)&&valid(bit)
            &&(active_&caps_&bit)?0:amount;
    }
};

inline void put32(std::uint8_t* p,std::uint32_t x){for(int i=0;i<4;++i)p[i]=static_cast<std::uint8_t>(x>>(8*i));}
inline void put64(std::uint8_t* p,std::uint64_t x){for(int i=0;i<8;++i)p[i]=static_cast<std::uint8_t>(x>>(8*i));}
inline std::uint32_t get32(const std::uint8_t* p){std::uint32_t x=0;for(int i=0;i<4;++i)x|=std::uint32_t(p[i])<<(8*i);return x;}
inline std::uint64_t get64(const std::uint8_t* p){std::uint64_t x=0;for(int i=0;i<8;++i)x|=std::uint64_t(p[i])<<(8*i);return x;}
inline std::array<std::uint8_t,24> encode(status s) {
    std::array<std::uint8_t,24> result{'S','T','A','T'};put64(result.data()+4,s.epoch);
    put32(result.data()+12,static_cast<std::uint32_t>(s.session));put32(result.data()+16,s.supported);put32(result.data()+20,s.active);
    return result;
}
}

