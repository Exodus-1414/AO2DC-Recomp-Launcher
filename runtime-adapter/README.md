# Native adapter protocol v1 (source-only)
This independent original interface is not a game hook, native recompilation
engine, injection mechanism, trainer, or a ready-to-install game DLL.
The launcher can communicate with a voluntarily linked native host, and the
test program demonstrates the real IPC with invented events. It does not modify
the existing published kit. No game assets or code are included.

## Integration prerequisites
The pinned BrewSparrow/ArmyOfTwoTDC-Recomp 1.7 build documentation describes
settings, SDK patches, local rebuild and saves. No documented gameplay event
API or mask import API is provided. ReXGlue's generic cvar registry supports
config settings; it does not implement damage/ammo/texture events. Do not
invent flag names or infer gameplay support from configuration variables.

In a separately authorized native project, prefer an official extension API
or obtain maintainer permission and documented callbacks. A compatible native
host must:
- Construct an ao2dc_bridge::policy and ao2dc_bridge::transport. Link the
  original headers in your own native source project, not via process injection.
- Call policy.begin(mode, supported) on every verified session transition;
  unknown by default, and on disconnect/reconnect. The bitmask must include
  only callbacks actually implemented and tested. Do not advertise a feature
  before a legitimate adapter can handle it. Online/unknown cannot enable it.
- Run transport.connect() then transport.poll() roughly every 250 ms on
  a dedicated worker, never on an audio, render, or gameplay thread.
  A failed operation closes the link and clears all requested flags. If there
  is no launcher pipe, continue normally. Stop on failed connection; new
  launcher Play creates a new connection, not a reused token.
- For an actual supported event, use policy.adjust(feature, positive amount,
  epoch, observed mode, local ownership) only if the values/meaning are verified
  and the host can synchronize the decision with the actual event application.
  Unknown context must preserve the original event. No unsafe extrapolation.
  The 1.5 s lease expires on missed heartbeats. All state is session-local.
  A transport acknowledgment is policy acceptance, not proof of gameplay.
- No save editing, online changes, arbitrary commands, path/file protocol
  or texture import are supported. The game must provide its own authorized
  texture API and format before mask loading can be implemented.

## IPC
Per-Play environment: AO2DC_BRIDGE_PIPE and AO2DC_BRIDGE_TOKEN. Random,
private to the launch, never persisted. Launcher named pipe is same-user only;
the client process ID must equal the directly launched native executable's PID.
The host connects to the local \\.\pipe namespace and authenticates with
the 16-byte token. This is a local cooperating-process protocol, not a
security boundary against a compromised same-user process.

Fixed-size byte stream, little-endian:
* Hello (20 bytes): ASCII A2R1, 16 raw token bytes.
* Host status (24): STAT, uint64 epoch, uint32 mode (0 unknown, 1 online,
  2 solo, 3 local co-op), uint32 capabilities, uint32 currently accepted mask.
* Launcher reply (16): CMND, uint64 epoch, uint32 requested mask.
* Bits 1/2/4/8/16/32/64/128: damage/ammo/purchase/special/reload wait/recoil/
  sprint cost/cooldown. The protocol does not authorize unverified hooks.

No external dependencies. Both sides reject unknown bits and stale sessions;
the launcher clears requested features on changed mode/capabilities/epoch or
stale heartbeat. Disconnect, lease expiry, and explicit disable fail closed.
The client uses bounded overlapped I/O on its worker; cancellation waits for
completion prior to releasing buffer storage.

## Test
Windows CI: CMake builds the original policy_test and mock_host, then the C#
test launches mock_host as a child, confirms the token/PID, opts into a mocked
local event, confirms receipt and transitions to online with all controls off.
No game executable is invoked. On a Linux shell the pure policy test can run:
  g++ -std=c++20 -pthread policy_test.cpp -o policy_test && ./policy_test

Do not install the mock in a game or publish it in launcher releases.

