# Experimental local native host and audio fingerprint probe

This is **source-only** original tooling for the already-built, verified 1.7 US kit.
It adds an actual native process connection (not a mock), but reports unknown
session and zero gameplay capabilities until a legitimate native event API is
connected. It records *metadata*, not sound samples, for candidate weapon-audio
identification. It does not yet change any sound, enable any cheat, or import masks.

## Prepare and test

1. Close the game, launcher and any native compilation. Extract the source-only
   toolkit into a separate folder; double-click **Start-Local-Probe.cmd** (Python
   3 with Tk is required). Choose **Prepare native kit**, then the existing
   folder containing `build_from_dump.bat` and `ao2dc_manifest.toml`.
2. The tool checks pinned upstream CMake and critical SDK patch fingerprints,
   verifies the applied patch-set stamp, and checks unique decoder source
   anchors. It refuses mismatches rather than trying another version. The two
   original source files are backed up under `ao2dc-local-native`; it writes
   only those two files and five small original helper source/header files.
   No game content, title update, saves, existing input tuning, or verification
   is modified. Do not run preparation during a build. Keep the backup folder.
3. In the updated launcher choose **Build only**. Keep your existing FSR and job
   settings (two jobs is a reasonable setting on a memory-constrained PC).
   Do not re-extract or reinstall the game. Even an incremental build may need
   free space and time for SDK compilation/linking.
4. In Diagnostics, enable **adapter connection on next Play** and **Audio
   fingerprint capture on next Play (Ctrl+F11)**, then Play. Open Runtime
   connection: expect Connected, unknown session and zero supported gameplay
   features. If connection is absent, send the launcher diagnostics.
5. In a quiet local/offline gameplay scene, hold Ctrl+F11 for about half a
   second, release, and remain still for at least five seconds. Wait another
   two seconds while audio continues. Repeat, firing during the five-second
   period. Keep the location, weapon and other sounds as similar as possible.
   Repeat both tests to check whether candidates recur.
6. Look under the native game's **working directory** in `logs` for
   `ao2dc-audio-probe-*.csv` files. They contain only timestamps relative to
   capture start, existing encoded-frame hashes, decoder context, sample-rate
   code, stereo flag and packet length. No recorded sound, sample bytes,
   personal details, credentials or game assets. The tool can compare two
   complete CSV captures: **Compare captures**, quiet baseline then firing.
   Share the comparison text or CSV metadata privately. Tags are *candidate*
   fingerprints, not verified gunfire IDs.

The optional per-launch capture takes at most 8192 records over five seconds;
contention drops records, a full buffer is marked truncated and rejected by the
analyzer. A brief write on the audio worker can cause a momentary hitch; it is
not a performance benchmark. A capture finishes on the next decoded frame after
the deadline; an idle/paused audio stream may not finalize immediately.
The diagnostic window's key chord is checked only when the native game is
foreground. Disabled by default. If no capture appears, do not change the
SDK or guess fingerprints; return the diagnostics.

## Recovery

Close all processes and select **Restore original source** then **Build only**.
The verified original CMake/audio source is restored only if the current files
still match the backed-up or prepared versions. Helpers and backups are retained.
The tool refuses unknown edits, incomplete backups or mismatched patch stamps.
If preparation or a rebuild fails, keep your backups and report the exact error.
Do not delete the cache or re-extract the disc.

## Developer notes

Uses bounded in-process metadata instrumentation of a hash already calculated by
the public SDK patch; no executable patching, injection, memory scanning, game
binary content or offset guesses. The host transport owns its worker thread,
never advertises unregistered cheats and does not receive game asset files.
The setup helper's tests use invented CMake/decoder fixtures, not game files.
Windows CI compiles the wrapper and WPF; validating the actual SDK ABI/build and
gameplay requires the owner's local kit. This package is not an upstream release.
