import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch
import setup_probe as p

C = p.CMAKE_ANCHOR + b"\n"
A = (p.INCLUDE_ANCHOR + b"\n" + p.HASH_MARKER + b"\n" + p.DECODE_ANCHOR +
     b"\n  if (decoded) {\n  }\n")

class Tests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        for path, contents in [(p.CMAKE, C), (p.AUDIO, A),
                (Path("build_from_dump.bat"), b"fixture"),
                (Path("ao2dc_manifest.toml"), b"fixture")]:
            self.put(path, contents)
        self.pins = {}
        for name in p.PINNED:
            data = name.encode()
            self.put(p.PATCHES/name, data)
            self.pins[name] = p.blob(data)
        stamp = "".join(f"{name}:{p.sha(name.encode())};" for name in sorted(self.pins))
        self.put(p.STAMP, p.sha(stamp.encode()).encode())
        for name, value in [("PINNED", self.pins), ("CMAKE_BLOB", p.blob(C))]:
            mock = patch.object(p, name, value)
            mock.start()
            self.addCleanup(mock.stop)
    def put(self, path, contents):
        path = self.root/path
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(contents)
    def test_install_restore_idempotent(self):
        p.transition(self.root)
        self.assertIn(b"target_sources", (self.root/p.CMAKE).read_bytes())
        self.assertIn(b"::ao2dc_local_probe::Observe", (self.root/p.AUDIO).read_bytes())
        p.transition(self.root)
        p.transition(self.root, True)
        self.assertEqual((self.root/p.CMAKE).read_bytes(), C)
        self.assertEqual((self.root/p.AUDIO).read_bytes(), A)
        p.transition(self.root)
    def test_stamp_rejected(self):
        self.put(p.STAMP, b"wrong")
        with self.assertRaises(p.ProbeError):
            p.transition(self.root)
        self.assertEqual((self.root/p.CMAKE).read_bytes(), C)
        self.assertFalse((self.root/p.LOCAL).exists())
    def test_refuses_existing_source_edits(self):
        self.put(p.CMAKE, C+b"# edited")
        with self.assertRaises(p.ProbeError):
            p.transition(self.root)
        self.assertFalse((self.root/p.LOCAL).exists())
    def test_restore_refuses_edits(self):
        p.transition(self.root)
        self.put(p.AUDIO, b"unrelated edit")
        with self.assertRaises(p.ProbeError):
            p.transition(self.root, True)
        self.assertEqual((self.root/p.AUDIO).read_bytes(), b"unrelated edit")
    def test_audio_anchor_strict(self):
        for changed in (A.replace(p.HASH_MARKER, b""), A.replace(b"if (decoded)", b"if (other)"), A+A):
            with self.assertRaises(p.ProbeError):
                p.audio_transform(changed)
    def test_rollback_after_second_write(self):
        original = p.write
        def fail(path, data, expected=None):
            if path == self.root/p.AUDIO and expected is not None:
                raise OSError("test simulated failure")
            return original(path, data, expected)
        with patch.object(p, "write", side_effect=fail):
            with self.assertRaises(OSError):
                p.transition(self.root)
        self.assertEqual((self.root/p.CMAKE).read_bytes(), C)
        self.assertEqual((self.root/p.AUDIO).read_bytes(), A)
        p.transition(self.root)
    def test_capture_comparison_and_incomplete(self):
        header = ",".join(p.HEADER)+"\n"
        quiet = "0,0000000000000001,2,3,0,4,0\n"
        firing = "1,0000000000000002,2,3,0,4,0\n"
        self.put(Path("quiet.csv"), (header+quiet+"END\n").encode())
        self.put(Path("fire.csv"), (header+quiet+firing+"END\n").encode())
        result = p.compare(self.root/"quiet.csv", self.root/"fire.csv")
        self.assertIn("0000000000000002", result)
        for body in (header+quiet, header+quiet.replace(",4,0", ",4,1")+"END\n"):
            self.put(Path("fire.csv"), body.encode())
            with self.assertRaises(p.ProbeError):
                p.parse_capture(self.root/"fire.csv")

if __name__ == "__main__":
    unittest.main()
