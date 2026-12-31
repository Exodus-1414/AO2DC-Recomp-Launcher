# AO2DC launcher development roadmap

## Current baseline — v0.4.3

v0.4.3 was published with a Windows installer and Velopack update packages after all four synthetic suites, the Windows launcher build, and a live upstream archive check passed. The owner’s v0.4.3 diagnostics confirmed all five previous tools, matching XEX/TU1 hashes, the included SDK, and FSR disabled using the existing AO2DC_FSR=0 flag. Configuration progressed beyond FidelityFX, then stopped at glslang's required Python interpreter lookup. Native game compilation and gameplay are not confirmed.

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
- [ ] Complete native build using the official kit and required toolchain (latest owner log: missing Python 3 at CMake step 5/7).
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
- [ ] Test proposed v0.4.4 Python preflight, interactive install, and child PATH refresh on the owner’s PC. Reuse existing verified files with Build only.
- [ ] Confirm the native build can complete with FSR disabled and that Play launches on the owner’s PC.
- [ ] Validate supported rendering settings and configurations on available hardware.
- [ ] Add focused regression coverage and document a Windows release smoke test.
- [ ] Consider new game-media support only if upstream supports and documents it; never bypass verification.

## First Claude Code assignment

Read AGENTS.md and CLAUDE.md. Review the existing launcher before implementing new changes. Prioritize the first milestone; use a separate branch for any fixes, provide evidence-based review notes, and report limitations. Any upstream-native engine investigation should take place in an appropriately licensed separate upstream checkout, not by copying game code or assets into this repo.

## Release discipline

The repository owner reviews changes, tests them and manually dispatches the existing release workflow on main with an unused version. Do not release a new version merely for documentation changes. Synthetic tests do not replace a local Windows smoke test or user-owned-disc test.


