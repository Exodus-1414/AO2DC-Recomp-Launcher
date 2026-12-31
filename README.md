# AO2DC Recomp Launcher

An independent Windows desktop launcher for the US Xbox 360 release of *Army of Two: The Devil's Cartel*. It imports your own game files and runs [BrewSparrow's existing native recompilation build kit](https://github.com/BrewSparrow/AO2DC-Recomp). It is not an emulator or a standalone game, and does not contain game assets, title updates, DLC, compiled game code or a game download.

## Launcher 0.4.1 (proposed)

- Original desert-tactical theme with Game, Settings and Diagnostics pages.
- Built-in read-only extraction for supported XDVDFS Xbox 360 disc images (trimmed XISO, common XGD2/XGD3 layouts). An already extracted disc folder is also accepted.
- SHA-256 verification, staged imports, backups of replaced folders, required Title Update 1 import and optional supported DLC.
- Install & build, background build output, and Play after verification and successful local compilation.
- Settings for fullscreen, window size, scaling, renderer, internal resolution, frame rate, mouse and keyboard, with config backups. Advanced settings remain available in the game (F4).
- Existing GitHub/Velopack launcher update feed remains in use.
- Build dependency preflight: detects working LLVM/Clang, Git, CMake 3.25+, Ninja and Visual Studio C++ x64 tools. Offers interactive installation of missing individual tools through WinGet, and a separate Visual Studio setup action.

## First setup

1. Install the launcher from this repository's Releases page.
2. Download the upstream **Ao2TDC-win64.zip** build kit from [its releases](https://github.com/BrewSparrow/AO2DC-Recomp/releases), not GitHub's generated source ZIP. Extract to a short path such as `C:\AO2DC-Recomp`.
3. Use **Build dependencies → Check dependencies** in the launcher. Choose **Install missing dependencies** for individual tools after reviewing the prompt, and use **Visual Studio setup** to install/modify the Desktop development with C++ workload yourself. Recheck tools before building. The launcher does not silently accept agreements or elevate itself; a build may still report additional SDK/toolchain errors. If WinGet is unavailable, install the upstream [build prerequisites](https://github.com/BrewSparrow/AO2DC-Recomp/blob/main/BUILDING.md): VS 2022 Build Tools with Desktop development with C++, LLVM/Clang, CMake and Git. The native build requires approximately 16 GB free RAM, 15 GB free disk space in addition to the disc import, and may take 30–90 minutes.
4. Select your original ISO (or its extracted folder), the kit folder, and your own Title Update 1 package. Click **Install & build**. You can follow progress on Diagnostics.
5. After the build succeeds, use **Play**. For previously installed assets, choose **Build only** once to establish a verified successful build in this launcher.

Target: Title ID `454109AB`, Media ID `60F8EF51`. The launcher checks the three documented XEX SHA-256 hashes and the required TU1 package. It does not convert game regions or support unrelated media IDs. The ISO is never rewritten. Replaced assets/update folders are renamed to backups, and incomplete import directories are preserved for inspection; these consume disk space.

DLC is optional and limited to the two upstream-supported package filenames. Online multiplayer is not supported. The bundled launcher does not download game content or install compiler tools without your approval. For unsupported image layouts, extract your own disc with the upstream recommended extractor and select the resulting folder instead.

## Publishing launcher releases

Run **Actions → Publish launcher release → Run workflow**, using a new version (0.4.1 for the proposed dependency update). The workflow runs synthetic disc-import and dependency-policy tests, builds the Windows launcher, then packages the installer and update feed. The installed launcher checks the stable release feed on startup and can update without a manual reinstall. Game files and the build kit are separate from launcher updates.

The synthetic test fixtures contain only invented data. The owner reported that v0.4.0 successfully extracted and verified the supported US disc and Title Update 1; the native build stopped because Clang and Git were not found. The v0.4.1 interactive installation and actual game compilation require a Windows smoke test. If your existing files are already verified, use Build only rather than re-extracting the disc.
