# Shared development instructions

These instructions apply to ChatGPT, Claude Code and human contributors to this repository.

## Project and scope

This is an independent C#/.NET 8 WPF Windows launcher for an existing native recompilation build kit for Army of Two: The Devil's Cartel. It is not the native recompilation engine. Use the user's own US Xbox 360 disc and title update; never include game dumps, game code, generated recompilation output, protected assets, DLC, keys or credentials in this repository, logs shared publicly, or release artifacts.

- Upstream kit and requirements: https://github.com/BrewSparrow/AO2DC-Recomp (read BUILDING.md and the relevant release documentation before changing integration).
- Target Title ID `454109AB`, Media ID `60F8EF51`, required Title Update 1. Validate against upstream documented SHA-256 values; do not bypass checks or claim that changing a region identifier makes a different disc compatible.
- The launcher does not replace the native compiler or redistribute the game. Preserve upstream licenses and distinguish launcher bugs from upstream engine bugs.
- Preserve the independent desert-tactical design: near-black, dark earth, sandstone and muted burgundy, with Game, Settings and Diagnostics pages. No copied game artwork or another launcher's exact interface.

## Repository map

- `AO2DCLauncher/MainWindow.xaml`: WPF interface.
- `AO2DCLauncher/MainWindow.xaml.cs`: input/import, verification, build, play, settings, diagnostics and updates.
- `AO2DCLauncher/DiscImage.cs`: read-only XDVDFS disc importer.
- `tests/DiscImporter.Tests/`: synthetic disc-image regression suite (no game data).
- `.github/workflows/launcher-release.yml`: manually dispatched Windows build and Velopack release packaging.
- `ROADMAP.md`: tested status, next work and handoff.

## Collaboration

1. Read these instructions, README.md and ROADMAP.md. Inspect git status and the latest commit before editing.
2. Use a separate branch (e.g. `claude/review-importer` or `chatgpt/fix-settings`) based on current main. If the working tree contains other people's changes, preserve them and ask before switching or overwriting.
3. Make small, focused, reviewable changes. Do not force-push, reset other contributors' work, or autonomously merge to main. Avoid unrelated refactors and dependency changes.
4. Run relevant tests and inspect the diff. Report exactly what passed, failed or could not run. Never claim a real ISO or gameplay test passed based on synthetic tests.
5. Open a pull request for owner review; include reproduction steps, test evidence, known limitations and changes to the roadmap if applicable. Do not publish releases, install tools with elevated privileges, or change repository secrets/settings without explicit owner approval.

## Windows build and tests

Run from repository root (PowerShell or terminal):

```powershell
dotnet run --project tests/DiscImporter.Tests/DiscImporter.Tests.csproj -c Release
dotnet build AO2DCLauncher/AO2DCLauncher.csproj -c Release
dotnet run --project AO2DCLauncher/AO2DCLauncher.csproj
```

The first command uses synthetic fixtures, the second needs the Windows .NET 8 SDK/WPF tooling, and the third opens the source launcher. To test gameplay, the owner must provide the correct local disc, TU1 and trusted upstream native kit. Keep them outside this Git working tree. Redact personal paths, tokens and private details in public issues.

## Safety and release invariants

- Keep original disc files read-only, use bounded parsing and safe paths, and stage/verify imports before replacing any installed files. Preserve backups and existing settings; ask before deleting files.
- Support the documented extracted-folder fallback; do not silently accept invalid hashes, unknown media layouts or unverified title updates. A launcher build is not a game build.
- Run only explicitly selected, trusted native kits. For future downloads use official upstream release endpoints, verify integrity where checksums are available, guard ZIP extraction against path traversal and avoid downloading proprietary game content.
- Keep settings compatible with upstream hardware.toml; preserve unrelated values and back up changes. Mark experimental features honestly.
- Keep Velopack package ID `AO2DCLauncher`, repository-pinned update feed and manual release workflow intact. A release must contain launcher components only, not local game files or a native build kit.
- Current Git repository uses SHA-256 object IDs; retain the existing checkout compatibility configuration unless tested. Release version is a new three-part version approved by the owner.
- Never store Claude/API tokens, GitHub credentials or personal data in commits. Keep permission prompts enabled. Do not run unattended privileged software installations.

## Handoffs

When handing work to another assistant, give branch name, commit SHA (if committed), changed files, current blocker, commands/tests with their actual results, and a specific next action. Update ROADMAP.md only with evidence-backed progress.
