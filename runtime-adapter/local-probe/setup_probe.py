"""Original local-kit preparation & capture comparison. No network or game data copy."""
from pathlib import Path
import argparse
import collections
import csv
import hashlib
import io
import json
import os
import re
import stat
import tempfile

HERE = Path(__file__).parent
CMAKE = Path("CMakeLists.txt")
AUDIO = Path("thirdparty/rexglue-sdk/src/audio/xma_context.cpp")
LOCAL = Path("ao2dc-local-native")
PATCHES = Path("thirdparty/patches")
STAMP = Path("thirdparty/rexglue-sdk/.ao2dc_patches_applied")
CMAKE_BLOB = "675ec8183dacb03a8eec6dfcc35848fa0ffb7857"
PINNED = {
    "0005-input-and-player-settings-window.patch": "d435dd19188fb6aa0a148944a550f86f0bbe2f1d",
    "0006-audio-underrun-fade-and-diagnostics.patch": "5d508a382b22434d9a5142ad92f147e1a8666641",
    "0009-xma-keep-output-valid-when-nothing-written.patch": "a90c4c12d062124f3ab8f3299389fa34bea34b82",
    "0010-xma-lifetime-trace-diagnostic.patch": "c8592fd3fdd9f0b1dd86395716a0d4ec1bb0484b",
}
CMAKE_ANCHOR = b"rexglue_setup_target(ao2dc GPU_PLUGINS xenos)"
INCLUDE_ANCHOR = b"#include <rex/audio/xma/decoder.h>"
DECODE_ANCHOR = b"const bool decoded = DecodePacket(av_context_, av_packet_, av_frame_);"
HASH_MARKER = b"ao2dc_frame_hash ^= uint64_t(data->is_stereo) << 63;"
HEADER = ["elapsed_ms", "frame_hash", "context", "rate_code", "stereo", "packet_bytes", "truncated"]
MAX_FILE = 2 * 1024 * 1024

class ProbeError(RuntimeError):
    pass

def sha(data):
    return hashlib.sha256(data).hexdigest()

def blob(data):
    return hashlib.sha1(b"blob " + str(len(data)).encode("ascii") + b"\0" + data).hexdigest()

def matches(data, expected):
    return expected in (blob(data), blob(data.replace(b"\r\n", b"\n")))

def no_links(path):
    for item in (path, *path.parents):
        try:
            info = item.lstat()
        except FileNotFoundError:
            continue
        if stat.S_ISLNK(info.st_mode) or getattr(info, "st_file_attributes", 0) & 0x400:
            raise ProbeError(f"Linked files/folders not supported: {item}")

def read(path, limit=MAX_FILE):
    no_links(path)
    if not path.is_file():
        raise ProbeError(f"Required file missing: {path}")
    with path.open("rb") as src:
        data = src.read(limit + 1)
    if len(data) > limit:
        raise ProbeError(f"File too large: {path.name}")
    return data

def write(path, data, expected=None):
    no_links(path)
    if expected is not None and read(path) != expected:
        raise ProbeError(f"File changed since inspection: {path}")
    fd, tmp = tempfile.mkstemp(prefix=".probe-", suffix=".tmp", dir=path.parent)
    try:
        with os.fdopen(fd, "wb") as stream:
            stream.write(data)
            stream.flush()
            os.fsync(stream.fileno())
        if expected is None:
            # Do not overwrite a helper, manifest or backup you didn't create.
            if path.exists():
                raise ProbeError(f"File already exists: {path}")
        elif read(path) != expected:
            raise ProbeError(f"File changed during preparation: {path}")
        os.replace(tmp, path)
    finally:
        if os.path.exists(tmp):
            os.unlink(tmp)

def unique(data, anchor):
    if data.count(anchor) != 1:
        raise ProbeError(f"Expected exactly one compatible anchor: {anchor.decode('ascii')}")

def cmake_transform(data):
    if not matches(data, CMAKE_BLOB):
        raise ProbeError("CMakeLists.txt does not match the pinned 1.7 version. No changes made.")
    unique(data, CMAKE_ANCHOR)
    nl = b"\r\n" if b"\r\n" in data else b"\n"
    return data.replace(CMAKE_ANCHOR, CMAKE_ANCHOR + nl +
        b'target_sources(ao2dc PRIVATE "${CMAKE_CURRENT_SOURCE_DIR}/ao2dc-local-native/native_host.cpp")', 1)

def audio_transform(data):
    for marker in (INCLUDE_ANCHOR, DECODE_ANCHOR, HASH_MARKER):
        unique(data, marker)
    if b"ao2dc_local_probe" in data or data.index(HASH_MARKER) > data.index(DECODE_ANCHOR):
        raise ProbeError("Audio source differs from the expected uninstrumented SDK.")
    nl = b"\r\n" if b"\r\n" in data else b"\n"
    pos = data.index(DECODE_ANCHOR) + len(DECODE_ANCHOR)
    # The next statement must be the success branch, not an unknown new path.
    m = re.match(rb"([ \t]*\r?\n[ \t]*if \(decoded\) \{)", data[pos:])
    if not m:
        raise ProbeError("Expected exact SDK decode-success branch.")
    end = pos + m.end()
    insert = nl + b"    if (av_packet_->size > 0) {" + nl + (
        b"      ::ao2dc_local_probe::Observe(ao2dc_frame_hash, id(), "
        b"static_cast<std::uint32_t>(data->sample_rate), bool(data->is_stereo), "
        b"static_cast<std::uint32_t>(av_packet_->size));"
    ) + nl + b"    }"
    result = data[:end] + insert + data[end:]
    return result.replace(INCLUDE_ANCHOR, INCLUDE_ANCHOR + nl + b'#include "ao2dc_local_audio_probe.hpp"', 1)

def verify_kit(root):
    no_links(root)
    for file in ("build_from_dump.bat", "ao2dc_manifest.toml"):
        read(root / file)
    for name, expected in PINNED.items():
        if not matches(read(root / PATCHES / name, 4 * MAX_FILE), expected):
            raise ProbeError(f"Pinned 1.7 patch does not match: {name}")
    files = sorted((root / PATCHES).glob("*.patch"))
    if not files or len(files) > 100:
        raise ProbeError("Unexpected SDK patch set.")
    raw = "".join(f"{p.name}:{sha(read(p, 4 * MAX_FILE))};" for p in files).encode("utf-8")
    if read(root / STAMP, 4096).decode("ascii").strip().lower() != sha(raw):
        raise ProbeError("SDK patch stamp is missing or stale. Complete an official build first. Do not edit the stamp.")

def helpers(root):
    # When distributed standalone the bridge headers are next to the tool.
    def source(name):
        p = HERE / name
        return read(p if p.is_file() else HERE.parent / name)
    return {
        root / LOCAL / name: source(name)
        for name in ("native_host.cpp", "bridge_host.hpp", "bridge_windows.hpp")
    } | {
        root / AUDIO.parent / name: source(name)
        for name in ("ao2dc_local_audio_probe.hpp", "audio_probe_core.hpp")
    }

def transition(root, restore=False):
    root = Path(root).expanduser().absolute()
    verify_kit(root)
    directory = root / LOCAL
    manifest = directory / "backup.json"
    targets = [(root / CMAKE, directory / "cmake.original", cmake_transform),
               (root / AUDIO, directory / "audio.original", audio_transform)]
    no_links(directory)
    if directory.exists():
        info = json.loads(read(manifest, 16384))
        if info.get("version") != 1:
            raise ProbeError("Unknown backup version. Nothing changed.")
        plan = []
        for index, (target, backup, transform) in enumerate(targets):
            old = read(backup)
            new = transform(old)
            if info.get("hashes", {}).get(str(index)) != [sha(old), sha(new)]:
                raise ProbeError("Backup verification failed. Nothing changed.")
            current = read(target)
            if current not in (old, new):
                raise ProbeError(f"Local edits detected: {target.name}. Nothing changed.")
            plan.append((target, current, old if restore else new))
    else:
        if restore:
            raise ProbeError("No native-probe backups found.")
        prepared = [(target, backup, read(target), transform) for target, backup, transform in targets]
        pairs = [(target, backup, old, transform(old)) for target, backup, old, transform in prepared]
        for path in helpers(root):
            no_links(path)
            if path.exists():
                raise ProbeError(f"Unexpected helper already exists: {path.name}")
        directory.mkdir()
        hashes = {}
        for i, (_, backup, old, new) in enumerate(pairs):
            write(backup, old)
            hashes[str(i)] = [sha(old), sha(new)]
        write(manifest, json.dumps({"version": 1, "hashes": hashes}, indent=2).encode())
        plan = [(target, old, new) for target, _, old, new in pairs]
    if not restore:
        support = helpers(root)
        for path, data in support.items():
            no_links(path)
            if path.exists() and read(path) != data:
                raise ProbeError(f"Existing helper has local edits: {path.name}. Nothing changed.")
        for path, data in support.items():
            if not path.exists():
                write(path, data)
    completed = []
    try:
        for target, old, new in plan:
            if old != new:
                write(target, new, old)
                completed.append((target, old, new))
    except Exception:
        for target, old, new in reversed(completed):
            try:
                write(target, old, new)
            except Exception as exc:
                print(f"Automatic rollback stopped for {target.name}: {exc}. Original backup retained.")
        raise
    return ("Original source restored; helpers and backups retained." if restore else
            "Native host and diagnostic source prepared. Backups retained.") + " Rebuild incrementally using Build only."

def parse_capture(path):
    data = read(Path(path))
    reader = csv.reader(io.StringIO(data.decode("ascii"), newline=""))
    if next(reader, None) != HEADER:
        raise ProbeError("Not a native audio fingerprint capture.")
    counts = collections.Counter()
    previous = -1
    rows = 0
    for r in reader:
        if r == ["END"]:
            if next(reader, None) is not None or not rows:
                raise ProbeError("Empty capture or unexpected trailing data.")
            return counts
        if len(r) != 7 or not re.fullmatch(r"[0-9a-f]{16}", r[1]):
            raise ProbeError("Malformed capture row.")
        try:
            elapsed, context, rate, stereo, length, truncated = map(int, [r[0], *r[2:]])
        except ValueError as exc:
            raise ProbeError("Invalid numeric capture field.") from exc
        if not (0 <= elapsed < 5000 and previous <= elapsed and
                0 <= context <= 0xffffffff and 0 <= rate <= 0xffffffff and
                stereo in (0, 1) and 0 < length <= 0xffffffff and truncated == 0):
            raise ProbeError("Invalid or truncated capture. Repeat the test.")
        previous = elapsed
        rows += 1
        if rows > 8192:
            raise ProbeError("Capture exceeds record limit.")
        counts[(r[1], rate, stereo, length)] += 1
    raise ProbeError("Capture incomplete. Wait for a later decoded frame after five seconds.")

def compare(baseline, firing):
    quiet, test = parse_capture(baseline), parse_capture(firing)
    candidates = [(h, rate, stereo, length, quiet[key], count)
        for key, count in test.items() for h, rate, stereo, length in [key]
        if count > quiet[key]]
    candidates.sort(key=lambda r: (r[4] == 0, r[5] - r[4], r[5], r[0]), reverse=True)
    lines = ["Candidate fingerprints (not confirmed weapon events); repeat to validate.",
             f"Baseline frames: {sum(quiet.values())}; firing frames: {sum(test.values())}",
             "fingerprint         rate stereo bytes   quiet fire"]
    lines += [f"{h} {rate:>4} {stereo:>6} {length:>5} {q:>7} {f:>4}"
              for h, rate, stereo, length, q, f in candidates[:40]]
    return "\n".join(lines)

def gui():
    import tkinter as tk
    from tkinter import filedialog, messagebox
    win = tk.Tk()
    win.title("AO2DC local native probe")
    win.geometry("650x430")
    tk.Label(win, text="Experimental native host and audio diagnostic", font=("Segoe UI", 15, "bold")).pack(pady=12)
    tk.Label(win, text="Close the game and launcher before preparing or restoring.\nSelect your existing, already-built 1.7 kit. No ISO, save or title update is changed.").pack(pady=5)
    output = tk.Text(win, wrap="word", height=12)
    def run(restore):
        folder = filedialog.askdirectory(title="Choose folder containing build_from_dump.bat")
        if not folder:
            return
        if not messagebox.askyesno("Confirm", ("Restore original source?" if restore else
                "Prepare experimental source and preserve backups?") + "\nClose game and builds first."):
            return
        try:
            result = transition(folder, restore)
        except Exception as exc:
            result = f"Stopped: {exc}"
        output.delete("1.0", "end")
        output.insert("end", result)
    def analysis():
        first = filedialog.askopenfilename(title="Choose quiet baseline capture", filetypes=[("CSV", "*.csv")])
        if not first:
            return
        second = filedialog.askopenfilename(title="Choose firing capture", filetypes=[("CSV", "*.csv")])
        if second:
            try:
                result = compare(first, second)
            except Exception as exc:
                result = f"Stopped: {exc}"
            output.delete("1.0", "end")
            output.insert("end", result)
    for caption, action in [("Prepare native kit", lambda: run(False)),
                            ("Restore original source", lambda: run(True)), ("Compare captures", analysis)]:
        tk.Button(win, text=caption, command=action, width=30).pack(pady=3)
    output.pack(fill="both", expand=True, padx=12, pady=8)
    win.mainloop()

if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", nargs="?", choices=("prepare", "restore", "compare"))
    parser.add_argument("paths", nargs="*")
    args = parser.parse_args()
    try:
        if not args.action:
            gui()
        elif args.action == "compare" and len(args.paths) == 2:
            print(compare(*args.paths))
        elif args.action in ("prepare", "restore") and len(args.paths) == 1:
            print(transition(args.paths[0], args.action == "restore"))
        else:
            parser.error("prepare/restore require one kit folder; compare requires two captures")
    except Exception as exc:
        parser.exit(1, f"Stopped: {exc}\n")
