# AO2DC launcher development roadmap

## Current baseline — v0.4.4

v0.4.4 was published with a Windows installer and Velopack update packages after all four validation suites, a real Python 3.13 interpreter probe, the Windows launcher build and the live upstream archive check passed. The owner’s more recent log shows native SDK compilation reached task 721/723 (linking the SDK executable) after the Python workaround, with warnings but no fatal errors in that supplied excerpt. The owner later confirmed native compilation succeeded with FSR disabled and the game reached the main menu; sustained gameplay remains unverified.

### Implemented (launcher level)

- [x] Windows C#/.NET 8 WPF launcher
- [x] Independent sandstone, burgundy and dark-earth theme
- [x] GitHub Releases/Velopack launcher updates
- [x] Managed read-only XDVDFS importer and extracted-folder option
- [x] SHA-256 disc checks and required Title Update 1 validation
- [x] Staged import with preservation of replaced asset/update folders
- [x] Background native build-kit invocation, diagnostics and Play gating
- [x] Upstream-supported graphics and input options, hardware.toml backup
- [x] Dependency preflight UI and interactive installer (Windows build and policy tests passed)

### Milestone 1 — Verify the existing installation flow

- [x] Test importer using the owner's US Media ID 60F8EF51 disc; launcher log confirms layout and all three upstream XEX hashes.
- [x] Confirm Title Update 1 import and required SHA-256 verification.
- [x] Complete native build using the official kit and required toolchain (owner log: all seven stages, exit code 0, FSR disabled).
- [ ] Confirm first launch and gameplay, settings persistence, update behavior and diagnostic logs on Windows.
- [ ] Review malformed disc handling, low disk space, reparse-point handling, recovery after failed builds, and external settings changes. Add synthetic regressions where possible.
- [ ] Document reproducible issues with sanitized logs, then fix and retest individually.

### Milestone 2 — Reduce initial setup

- [ ] Validate the v0.4.1 interactive WinGet installer on the owner’s Windows PC (PR build and policy tests passed). The implementation checks detected tools and refreshes the build child PATH without changing global settings.
- [x] Windows CI live smoke test passed for v0.4.2: the actual pinned upstream 1.7 archive was downloaded, SHA-256 checked, safely unpacked, and build-kit root/SDK files verified. All offline regressions and launcher compilation passed.
- [ ] Validate the downloader UI, cancellation and installation flow on the owner's PC; actual game build still pending.
- [ ] Smoke-test the opt-in individual WinGet tool installer and separate Visual Studio C++ setup; no silent privileged installation.
- [ ] Provide an approachable first-run wizard with a repair/retry path and preserve existing installations and backups.

### Milestone 3 — Polish and stability

- [x] v0.4.3 CI validated FSR policy, recovery and Windows compilation. Owner’s latest log confirms FSR-disabled configuration advances past the previous failure; the live remote probe, fallback retry, and Bilinear prompt have not been exercised on that PC.
- [x] v0.4.4 CI validated the real Python 3.13 interpreter probe and Windows compilation. Owner reported progress beyond the earlier Python blocker.
- [ ] Test live Python installation/preflight UI and child PATH refresh on the owner’s PC.
- [ ] Test proposed v0.4.5 resource-aware job limit, free RAM/disk warnings, and live batch counter on the owner’s PC. Benchmark peak RAM and build duration before making performance claims.
- [x] Owner confirmed native build completed with FSR disabled, followed by a boot to the main menu. Frame drops and input latency need investigation.
- [ ] Validate supported rendering settings and configurations on available hardware.
- [ ] Add focused regression coverage and document a Windows release smoke test.
- [ ] Consider new game-media support only if upstream supports and documents it; never bypass verification.

## First Claude Code assignment

Read AGENTS.md and CLAUDE.md. Review the existing launcher before implementing new changes. Prioritize the first milestone; use a separate branch for any fixes, provide evidence-based review notes, and report limitations. Any upstream-native engine investigation should take place in an appropriately licensed separate upstream checkout, not by copying game code or assets into this repo.

## Release discipline

The repository owner reviews changes, tests them and manually dispatches the existing release workflow on main with an unused version. Do not release a new version merely for documentation changes. Synthetic tests do not replace a local Windows smoke test or user-owned-disc test.




## Proposed 0.5.0 launcher expansion

Owner diagnostics confirmed the full 1.7 native build completed with code 0 and FSR disabled, followed by a successful boot to the main menu. The owner reports frame drops/input delay; gameplay stability and profile unlock behavior remain unverified. Do not claim measured performance gains before repeatable tests.

- [ ] Windows smoke test then test each settings preset on the owner’s existing verified kit, compare FPS and latency, use the new runtime diagnostics and preserve shader cache.
- [ ] Validate installed GPU enumeration, keyboard binding capture, settings-backup restoration, drag/drop, local kit switching, desktop shortcut, staging Recycle Bin action, process session tracking and diagnostic export.
- [ ] Test F6 upstream backup/restore and local Player 2 profile flows on a separate disposable save, not by editing active data.
- [ ] Investigate upstream support for actual offline achievement catalog, dedicated supported shader pre-warm, runtime control improvements, co-op networking and mask customization separately. Do not claim these implemented in launcher.
- [ ] Keep online matchmaking, compiled game code redistribution, unverified runtime downloads and destructive cleanup out of launcher releases. Release channels/version downloads remain limited to the verified pinned kit and existing stable launcher feed until more kit releases can be verified.

- [ ] Smoke-test config-only JSON mod profiles (preview/apply/export/restore) and rejected malformed profiles. Offline cheat flags require documented runtime support; do not inject or patch code or edit saves.

## Proposed 0.5.1 player tools

- v0.5.0 was merged after all five CI suites and Windows compilation passed. Verify on the owner’s existing install; real performance changes are not benchmarked.
- [ ] Check local read-only achievement file format and compare displayed IDs/count after an earned unlock. No catalog is bundled.
- [ ] Verify a real F6-generated backup and restore through F6 only. Inspector tests use invented fixture files, not game saves.
- [ ] Capture repeatable short sessions with Performance versus Balanced preset, analyze completed traces; compare p95/p99 and swap rate, not claimed input latency. Keep shader caches intact.
- [ ] Smoke-test config profile library, audio/texture controls and startup flags on owner's existing kit.
- [ ] Upstream runtime dependencies: a documented offline gameplay-cheat API, custom-mask/asset overlay support, shader pre-warm CLI, full achievement metadata and local/online multiplayer networking. These are not launcher-only additions and remain unimplemented.

## Proposed native workshop integration

- [ ] Windows build and owner smoke test for Mods → Mask Studio, all shapes/stamps, undo/redo, erasing, JSON project reopening, and guide-free transparent PNG export. The new editor is launcher-only; it does not load textures into the game.
- [ ] Validate offline cheat simulation policy and pixel erasing with synthetic regression tests. Cheat lab uses invented events, no native adapter or gameplay changes. Actual offline gameplay and texture integration still need documented upstream capabilities.
- [ ] Owner review of the workshop after PR #7 merged; preserve all player tools and use an owner-approved unused version at publication.

## Proposed runtime adapter transport

- [ ] Validate the launcher/native mock handshake, same-child PID and token checks, session transitions, capability masking, disconnect and lease expiry. Native test host is synthetic and is not part of any launcher release.
- [ ] Implement a separately licensed native host integration against documented game-side event callbacks; register only verified features and call policy only for confirmed local/offline operations. No guessed offsets or reconstructed game code.
- [ ] Establish supported texture import/UV and material format before extending the protocol to custom masks; protocol v1 contains no file transfer or texture loading.


## Experimental local native probe

- [ ] Owner smoke test the source-only reversible 1.7 kit preparation and incremental rebuild; confirm the real native host connects with unknown session / zero capabilities. No gameplay hook is registered.
- [ ] Compare repeated quiet and firing five-second metadata-only audio captures; validate candidate fingerprints before designing an opt-in sound substitution. Encoded frame fingerprints are not sound event IDs; no audio output is replaced.
- [ ] Obtain independently verified, offline-only gameplay callbacks and mask asset-loading contract before enabling actual cheats or exporting masks into the game.
- [ ] Windows CI compiles the standalone wrapper and tests synthetic fixtures; actual native SDK build and game testing remain pending.
