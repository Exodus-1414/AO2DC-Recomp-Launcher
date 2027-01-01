#pragma once
#include "audio_probe_core.hpp"
// Intended for the existing SDK decoder's already-calculated frame fingerprint.
// No asset reads, sample extraction or replacement. Enabled explicitly per launch.
#ifdef _WIN32
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#include <cstdio>
#include <cwchar>
namespace ao2dc_local_probe {
inline bool Enabled() noexcept {
    wchar_t value[2]{};
    return GetEnvironmentVariableW(L"AO2DC_NATIVE_AUDIO_PROBE", value, 2) == 1 && value[0] == L'1';
}
inline bool Chord() noexcept {
    // Resolve user32 exports from the already loaded Windows module. No DLL injection.
    HMODULE user = GetModuleHandleW(L"user32.dll");
    if (!user) return false;
    using Foreground = HWND (WINAPI*)();
    using WindowPid = DWORD (WINAPI*)(HWND, LPDWORD);
    using KeyState = SHORT (WINAPI*)(int);
    static auto foreground = reinterpret_cast<Foreground>(GetProcAddress(user, "GetForegroundWindow"));
    static auto window_pid = reinterpret_cast<WindowPid>(GetProcAddress(user, "GetWindowThreadProcessId"));
    static auto key_state = reinterpret_cast<KeyState>(GetProcAddress(user, "GetAsyncKeyState"));
    if (!foreground || !window_pid || !key_state) return false;
    DWORD pid = 0;
    window_pid(foreground(), &pid);
    return pid == GetCurrentProcessId() && (key_state(VK_CONTROL) & 0x8000) && (key_state(VK_F11) & 0x8000);
}
inline void Save(const Capture& c) noexcept {
    // Dedicated, relative child directory; never overwrite an existing log.
    if (!CreateDirectoryW(L"logs", nullptr) && GetLastError() != ERROR_ALREADY_EXISTS) return;
    DWORD attrs = GetFileAttributesW(L"logs");
    if (attrs == INVALID_FILE_ATTRIBUTES || !(attrs & FILE_ATTRIBUTE_DIRECTORY) ||
        (attrs & FILE_ATTRIBUTE_REPARSE_POINT)) return;
    wchar_t path[128]{};
    if (std::swprintf(path, 128, L"logs\\ao2dc-audio-probe-%lu-%llu.csv",
                   static_cast<unsigned long>(GetCurrentProcessId()),
                   static_cast<unsigned long long>(c.start)) < 0) return;
    HANDLE h = CreateFileW(path, GENERIC_WRITE, 0, nullptr, CREATE_NEW, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h == INVALID_HANDLE_VALUE) return;
    // Buffer writes; fixed upper bound. One short flush on capture completion.
    char buffer[8192]{};
    size_t used = 0;
    bool ok = true;
    auto flush = [&] {
        DWORD written = 0;
        if (used && (!WriteFile(h, buffer, static_cast<DWORD>(used), &written, nullptr) || written != used))
            ok = false;
        used = 0;
    };
    auto line = [&](const char* fmt, auto... args) {
        if (!ok) return;
        if (sizeof(buffer)-used < 128) flush();
        if (!ok) return;
        int n = std::snprintf(buffer+used, sizeof(buffer)-used, fmt, args...);
        if (n < 0 || static_cast<size_t>(n) >= sizeof(buffer)-used) { ok = false; return; }
        used += static_cast<size_t>(n);
    };
    line("elapsed_ms,frame_hash,context,rate_code,stereo,packet_bytes,truncated\n");
    for (size_t i = 0; i < c.count && ok; ++i) {
        const auto& r = c.records[i];
        line("%u,%016llx,%u,%u,%u,%u,%u\n", r.elapsed_ms,
             static_cast<unsigned long long>(r.hash), r.context, r.rate, r.stereo ? 1u:0u,
             r.bytes, c.truncated ? 1u:0u);
    }
    if (ok) line("END\n");
    flush();
    CloseHandle(h);
    // No deletion of partial output; the analyzer rejects malformed rows.
}
inline void Observe(std::uint64_t hash, std::uint32_t context, std::uint32_t rate,
                    bool stereo, std::uint32_t bytes) noexcept {
    static const bool enabled = Enabled();
    if (!enabled) return;
    static SRWLOCK lock = SRWLOCK_INIT;
    static Capture capture;
    static bool held = false;
    static std::uint64_t next_poll = 0;
    // Never wait on another audio worker. Contended records are intentionally omitted.
    if (!TryAcquireSRWLockExclusive(&lock)) return;
    auto now = GetTickCount64();
    if (capture.expired(now)) { capture.active = false; Save(capture); }
    if (now >= next_poll) {
        next_poll = now + 25;
        bool chord = Chord();
        if (chord && !held && !capture.active) capture.begin(now);
        held = chord;
    }
    capture.observe(now, hash, context, rate, stereo, bytes);
    ReleaseSRWLockExclusive(&lock);
}
}
#else
namespace ao2dc_local_probe {
inline void Observe(std::uint64_t, std::uint32_t, std::uint32_t, bool, std::uint32_t) noexcept {}
}
#endif
