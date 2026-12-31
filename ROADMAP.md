# AO2DC launcher development roadmap

## Current baseline — v0.4.0

The GitHub release was published with a Windows installer and Velopack update packages. Its workflow successfully ran synthetic importer tests, built the launcher and packaged the update. Actual disc extraction, the user's native recompilation, and gameplay have not yet been confirmed.

### Implemented (launcher level)

- [x] Windows C#/.NET 8 WPF launcher
- [x] Independent sandstone, burgundy and dark-earth theme
- [x] GitHub Releases/Velopack launcher updates
- [x] Managed read-only XDVDFS importer and extracted-folder option
- [x] SHA-256 disc checks and required Title Update 1 validation
- [x] Staged import with preservation of replaced asset/update folders
- [x] Background native build-kit invocation, diagnostics and Play gating
- [x] Upstream-supported graphics and input options, hardware.toml backup

### Milestone 1 — Verify the existing installation flow

- [ ] Test importer using the owner's US Media ID 60F8EF51 disc; compare extracted layout and hashes against upstream documentation.
- [ ] Confirm TU1 import and the complete native build using the official kit and required toolchain.
- [ ] Confirm first launch and gameplay, settings persistence, update behavior and diagnostic logs on Windows.
- [ ] Review malformed disc handling, low disk space, reparse-point handling, recovery after failed builds, and external settings changes. Add synthetic regressions where possible.
- [ ] Document reproducible issues with sanitized logs, then fix and retest individually.

### Milestone 2 — Reduce initial setup

- [ ] Detect and report missing native dependencies before starting the build.
- [ ] Design an optional, owner-approved build-kit downloader from official upstream releases with pinned version, integrity checks, safe extraction, and a distinct install directory.
- [ ] Add an opt-in prerequisite installer from verified official sources, with clear permissions, estimates and progress. No silent privileged installation.
- [ ] Provide an approachable first-run wizard with a repair/retry path and preserve existing installations and backups.

### Milestone 3 — Polish and stability

- [ ] Improve progress and troubleshooting guidance based on real native build logs.
- [ ] Validate supported rendering settings and configurations on available hardware.
- [ ] Add focused regression coverage and document a Windows release smoke test.
- [ ] Consider new game-media support only if upstream supports and documents it; never bypass verification.

## First Claude Code assignment

Read AGENTS.md and CLAUDE.md. Review the existing launcher before implementing new changes. Prioritize the first milestone; use a separate branch for any fixes, provide evidence-based review notes, and report limitations. Any upstream-native engine investigation should take place in an appropriately licensed separate upstream checkout, not by copying game code or assets into this repo.

## Release discipline

The repository owner reviews changes, tests them and manually dispatches the existing release workflow on main with an unused version. Do not release a new version merely for documentation changes. Synthetic tests do not replace a local Windows smoke test or user-owned-disc test.
