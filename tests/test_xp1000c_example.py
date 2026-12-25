"""Pure-logic tests for examples/xp1000c-conversion scripts."""
import importlib.util
import json
import pathlib
import tempfile
import unittest

EXAMPLE = (pathlib.Path(__file__).resolve().parent.parent
           / "examples" / "xp1000c-conversion")


def load(name):
    spec = importlib.util.spec_from_file_location(name, EXAMPLE / f"{name}.py")
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


build_spec = load("build_spec")
extract_mce = load("extract_mce")


class ChannelAddressTest(unittest.TestCase):
    def test_bit_hex(self):
        self.assertEqual(build_spec.channel_address("读写P0000.A"),
                         ("P0000.A", None))
        self.assertEqual(build_spec.channel_address("只读M0004.B"),
                         ("M0004.B", None))

    def test_d_word_variants(self):
        self.assertEqual(build_spec.channel_address("读写DWUB0100"),
                         ("D0100", "16-bit Unsigned"))
        self.assertEqual(build_spec.channel_address("读写DDUB0200"),
                         ("D0200", "32-bit Unsigned"))
        self.assertEqual(build_spec.channel_address("只读DDF0300"),
                         ("D0300", "32-bit Float"))


class BuildSpecTest(unittest.TestCase):
    def test_build_outputs(self):
        with tempfile.TemporaryDirectory() as d:
            work = pathlib.Path(d)
            (work / "extracted.json").write_text(json.dumps({
                "alarm": [{"data": "故障灯", "note": "", "priority": 0}],
                "windows": [{"id": 1, "name": "主画面", "control_count": 3,
                             "texts": ["主画面", "启动按钮", "故障灯"]}],
            }, ensure_ascii=False), encoding="utf-8")
            (work / "channel_map.json").write_text(json.dumps([
                {"channel": "读写M0001.0", "data_row": 0, "var": "启动按钮"},
                {"channel": "只读M0004.3", "data_row": 1, "var": "故障灯"},
                {"channel": "读写DWUB0100", "data_row": 2, "var": "计数"},
                {"channel": "读写M0002.0", "data_row": -1, "var": None},
            ], ensure_ascii=False), encoding="utf-8")
            build_spec.build(work, "MT8106iE", 1024, 600)
            spec = json.loads((work / "spec.json").read_text("utf-8"))
            self.assertEqual(spec["hmi"]["model"], "MT8106iE")
            types = [o["type"] for o in spec["windows"][0]["objects"]]
            self.assertIn("toggle_switch", types)
            self.assertIn("bit_lamp", types)
            tags = (work / "tags.csv").read_text("utf-8")
            self.assertIn("D0100", tags)
            self.assertNotIn("M0002.0", tags)  # unconnected excluded
            coverage = json.loads((work / "coverage.json").read_text("utf-8"))
            self.assertEqual(coverage["uncovered"], ["计数"])


class ExtractHelpersTest(unittest.TestCase):
    def test_fix_text(self):
        self.assertEqual(extract_mce.fix_text("abc"), "abc")
        self.assertEqual(extract_mce.fix_text(None), None)


if __name__ == "__main__":
    unittest.main()
