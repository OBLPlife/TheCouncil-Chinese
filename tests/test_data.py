"""All fixtures are synthetic. No game, C# compiler or translations required."""
import json
import struct
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import build


def sample_font():
    key = b"data/gui/fonts/test.fnt"
    tex = b"data/gui/textures/test.texture.dds"
    dims = struct.pack("<4I", 8, 8, 16, 16)
    records = struct.pack("<I4H3h2B", 0x6d4b, 1, 9, 4, 4, -1, 0, 4, 0, 1)
    pixels = bytes(range(256))*2
    face = b"".join(map(build.field, (key, tex, dims, records, pixels)))
    # Names are fixed width for this test. Keep all field boundaries identical.
    second = face.replace(b"test.", b"more.")
    return b"CYF2"+face+second+build.integer(0)


class Formats(unittest.TestCase):
    def test_text_keys(self):
        loc = "data/localization/sample_loc_en_0.db"
        rows = [[loc, "key", ["left"], ["right"], "试验　{0}"],
                [loc, "key", ["next"], ["other"], "题目\n第二行"]]
        self.assertEqual(build.read_trans(build.trans(rows)), rows)
        with self.assertRaises(ValueError):
            build.trans(rows+rows)
        with self.assertRaises(ValueError):
            build.trans([[loc,"key",[],[],""]])
        with self.assertRaises(ValueError):
            build.trans([[loc,"bad\0",[],[],"测试"]])

    def test_glyphs(self):
        raw = sample_font()
        packed = build.font_blocks(raw)
        self.assertLess(len(packed), len(raw))
        self.assertEqual(build.font_blocks(packed, True), raw)
        for corrupt in (packed[:12], packed+b"!", b"????"+packed[4:],
                        packed[:-8]+build.integer(-9)+packed[-4:]):
            with self.assertRaises((ValueError, struct.error)):
                build.font_blocks(corrupt, True)

    def test_envelope(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            rows = [["data/localization/test_loc_en_0.db","sample",[],[],"示例"]]
            values = [(json.dumps(rows[0],ensure_ascii=False,separators=(",",":"))+"\n").encode(),
                      (json.dumps([["[test]","[示例]"]],ensure_ascii=False,indent=2)+"\n").encode(),
                      sample_font(),b"{}"]
            for name,data in zip(build.NAMES,values):
                (root/name).write_bytes(data)
            envelope = build.payload(root)
            # Just a byte container, never executed.
            file = root/"container.bin"
            file.write_bytes(b"MZ"+envelope+b"padding")
            build.unpack_data(file,root/"output")
            self.assertEqual(build.payload(root/"output"),envelope)
            for malformed in (b"MZ"+envelope[:-1],b"MZ"+envelope*2,b"header"+envelope):
                file.write_bytes(malformed)
                with self.assertRaises((ValueError,struct.error)):
                    build.from_exe(file)


if __name__ == "__main__":
    unittest.main()

