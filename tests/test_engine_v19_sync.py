"""引擎 v1.9.0 同步测试：新元件校验、引擎参数对齐、doctor/capabilities。"""
import unittest

from ebpro_claude.errors import ValidationError
from ebpro_claude.spec import Spec, validate_object
from ebpro_claude.tools.registry import build_registry


class FakeEngine:
    def __init__(self):
        self.calls = []

    def available(self):
        return True

    def call(self, method, params=None, timeout=None):
        self.calls.append((method, params))
        if method == "eb_read_window":
            return {"objects": [{"type": "word_lamp", "x": 10, "y": 10,
                                 "w": 120, "h": 40,
                                 "states": ["停机", "运行"]}]}
        return {"ok": True, "method": method}


def _spec(objects):
    return {"profile": "ebpro-497s-mt8106ip",
            "hmi": {"model": "MT8106iP", "width": 1024, "height": 600},
            "devices": [{"name": "LS XBM/XBC/XGK CPU DIRECT"}],
            "windows": [{"id": 11, "title": "运行总览", "objects": objects}]}


WORD_LAMP = {"type": "word_lamp", "x": 10, "y": 10, "w": 120, "h": 40,
             "device": "LS XBM/XBC/XGK CPU DIRECT", "addrType": "MW_Bit",
             "address": "100", "states": ["停机", "待机", "运行", "报警"]}


class TestNewObjectTypes(unittest.TestCase):
    def test_word_lamp_spec_valid(self):
        Spec(_spec([WORD_LAMP]))

    def test_option_list_and_word_switch_valid(self):
        Spec(_spec([
            {"type": "option_list", "x": 0, "y": 0, "w": 160, "h": 36,
             "items": ["配方 1", "配方 2"], "listStyle": "dropdown"},
            {"type": "word_switch", "x": 0, "y": 50, "w": 160, "h": 36,
             "states": ["手动", "自动"], "writeAddress": "200",
             "writeAddrType": "MW_Bit",
             "enableAddress": "P10", "enableAddrType": "PW_Bit",
             "disableBehavior": "gray"},
        ]))

    def test_bad_states_rejected(self):
        self.assertTrue(validate_object({**WORD_LAMP, "states": ["只有一个"]}))
        self.assertTrue(validate_object({**WORD_LAMP, "states": "停机"}))

    def test_bad_items_and_enums_rejected(self):
        base = {"type": "option_list", "x": 0, "y": 0, "w": 10, "h": 10}
        self.assertTrue(validate_object({**base, "items": []}))
        self.assertTrue(validate_object({**base, "listStyle": "tree"}))
        self.assertTrue(validate_object(
            {"type": "toggle_switch", "x": 0, "y": 0, "w": 10, "h": 10,
             "switchMode": "blink"}))

    def test_write_address_only_for_switches(self):
        self.assertTrue(validate_object({**WORD_LAMP, "writeAddress": "1"}))


class TestPasteAlignment(unittest.TestCase):
    def setUp(self):
        self.engine = FakeEngine()
        self.registry = build_registry(engine=self.engine)

    def test_paste_switches_then_pastes_with_ls_device(self):
        r = self.registry.call("eb_paste_objects",
                               {"window_id": 11, "spec": _spec([WORD_LAMP])})
        self.assertEqual(r["pasted"], 1)
        methods = [m for m, _ in self.engine.calls]
        self.assertEqual(methods, ["eb_manage_window", "eb_paste_objects",
                                   "eb_read_window"])
        self.assertEqual(self.engine.calls[0][1],
                         {"action": "switch", "windowId": 11})
        paste = self.engine.calls[1][1]
        self.assertEqual(paste["plcDeviceName"], "LS XBM/XBC/XGK CPU DIRECT")
        self.assertEqual(paste["objects"][0]["states"][2], "运行")
        self.assertEqual(self.engine.calls[2][1], {"windowId": 11})

    def test_paste_invalid_object_rejected_before_engine(self):
        with self.assertRaises(ValidationError):
            self.registry.call("eb_paste_objects",
                               {"window_id": 11,
                                "objects": [{**WORD_LAMP, "states": []}]})
        self.assertEqual(self.engine.calls, [])

    def test_read_window_param_translated(self):
        self.registry.call("eb_read_window", {"window_id": 12})
        self.assertEqual(self.engine.calls[0][1], {"windowId": 12})

    def test_capture_template_param_translated(self):
        self.registry.call("eb_capture_template", {"object_type": "wordlamp"})
        self.assertEqual(self.engine.calls[0],
                         ("eb_capture_template", {"templateName": "wordlamp"}))

    def test_compile_simulate_params_translated(self):
        self.registry.call("eb_compile", {"save_first": False})
        self.assertEqual(self.engine.calls[0][1], {"saveFirst": False})
        self.registry.call("eb_simulate", {})
        self.assertEqual(self.engine.calls[1][1],
                         {"mode": "start_and_capture"})


class TestDoctorCapabilities(unittest.TestCase):
    def test_engine_source_check_and_capabilities(self):
        registry = build_registry(engine=FakeEngine())
        checks = {c["name"]: c for c in registry.call("eb_doctor")["checks"]}
        self.assertTrue(checks["engine_source"]["ok"], checks["engine_source"])
        caps = registry.call("eb_capabilities")
        self.assertIn("v1.9.0", caps["engine"]["upstream"])
        self.assertFalse(caps["engine"]["verified_on_profile"])


if __name__ == "__main__":
    unittest.main()
