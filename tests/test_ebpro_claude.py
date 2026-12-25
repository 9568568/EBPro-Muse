"""EBPro-Muse 测试：规格/点表/lint/档案/plan-apply/工具层/MCP 协议/引擎契约。
unittest 风格，pytest 亦可直接跑。合成数据，无现场工程。
"""
import json
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))

from ebpro_claude.engine_client import EngineClient
from ebpro_claude.errors import (ConfirmationRequired, EngineUnavailable,
                                 PlanHashMismatch, ProfileMismatch,
                                 ValidationError)
from ebpro_claude.iotable import import_alarms, import_tags, infer_format, lookup_tag
from ebpro_claude.lint import binding_audit, compare_geometry, lint_spec
from ebpro_claude.offline import (apply_plan, create_workspace,
                                  deliver_package, lossless_roundtrip, make_plan)
from ebpro_claude.profiles import check_profile, load_profile
from ebpro_claude.server import MCPServer
from ebpro_claude.spec import Spec, build_five_page_spec, render_preview_html
from ebpro_claude.tools import build_registry

TAGS_CSV = """name,address,device
主电机运行,P00044.0,LS XBM/XBC/XGK CPU DIRECT
布带3故障,M00043.0,LS XBM/XBC/XGK CPU DIRECT
布带3故障指示,M00044.0,LS XBM/XBC/XGK CPU DIRECT
温度_32F,D0100,LS XBM/XBC/XGK CPU DIRECT
产量_32U,D0200,LS XBM/XBC/XGK CPU DIRECT
速度设定,D0300,LS XBM/XBC/XGK CPU DIRECT
温度_32F,D0999,LS XBM/XBC/XGK CPU DIRECT
"""
ALARMS_CSV = "name,address,category,message\n布带3停机,M00043.0,0,布带3停机\n"


def make_spec():
    tags = import_tags(text=TAGS_CSV)["tags"]
    alarms = import_alarms(text=ALARMS_CSV)["alarms"]
    return build_five_page_spec(tags, alarms)["spec"], tags


class TestIoTable(unittest.TestCase):
    def test_format_inference(self):
        self.assertEqual(infer_format("温度_32F"), "32-bit Float")
        self.assertEqual(infer_format("产量_32U"), "32-bit Unsigned")
        self.assertIsNone(infer_format("速度设定"))

    def test_import_dedup_and_warnings(self):
        r = import_tags(text=TAGS_CSV)
        self.assertEqual(r["count"], 6)
        self.assertEqual(r["duplicates"], ["温度_32F"])

    def test_near_name_lookup(self):
        tags = import_tags(text=TAGS_CSV)["tags"]
        self.assertTrue(lookup_tag(tags, "布带3故障")["found"])
        miss = lookup_tag(tags, "布带3")
        self.assertFalse(miss["found"])
        self.assertIn("布带3故障", miss["near"])


class TestSpecAndLayout(unittest.TestCase):
    def test_five_pages(self):
        spec, _ = make_spec()
        self.assertEqual([w["title"] for w in spec["windows"]],
                         ["运行总览", "手动操作", "参数设置", "报警记录", "IO监控"])
        Spec(spec)  # 自校验通过
        alarm_win = spec["windows"][3]
        self.assertTrue(any(o["type"] == "alarm_display" for o in alarm_win["objects"]))

    def test_geometry_locked_validation(self):
        spec, _ = make_spec()
        spec["windows"][0]["objects"][1]["x"] = "auto"
        with self.assertRaises(ValidationError):
            Spec(spec)

    def test_preview_html(self):
        spec, _ = make_spec()
        html_text = render_preview_html(spec)
        self.assertIn("运行总览", html_text)
        self.assertIn("温度_32F", html_text)


class TestLint(unittest.TestCase):
    def test_lint_clean_spec(self):
        spec, _ = make_spec()
        profile = load_profile("ebpro-497s-mt8106ip")
        result = lint_spec(spec, profile)
        self.assertTrue(result["ok"], result["issues"])

    def test_lint_accepts_ls_hex_bit_address(self):
        # LS XGB 位地址位号为十六进制（P0000.A / M0001.F），lint 不得误报非法
        spec, _ = make_spec()
        spec["windows"][0]["objects"].append(
            {"type": "bit_lamp", "x": 24, "y": 300, "w": 48, "h": 32,
             "tag": "左给料启动", "address": "P0000.A"})
        spec["windows"][0]["objects"].append(
            {"type": "bit_lamp", "x": 120, "y": 300, "w": 48, "h": 32,
             "tag": "右给料停止", "address": "M0001.F"})
        result = lint_spec(spec, load_profile("ebpro-497s-mt8106ip"))
        self.assertFalse([i for i in result["issues"] if "地址非法" in i["message"]])

    def test_lint_catches_bounds_and_bg_state(self):
        spec, _ = make_spec()
        spec["windows"][0]["background_state"] = 1  # 运行总览误引报警页状态
        spec["windows"][0]["objects"][1]["x"] = 2000
        result = lint_spec(spec, load_profile("ebpro-497s-mt8106ip"))
        self.assertFalse(result["ok"])
        msgs = " ".join(i["message"] for i in result["issues"])
        self.assertIn("背景状态号误引", msgs)
        self.assertIn("越界", msgs)

    def test_binding_audit(self):
        spec, tags = make_spec()
        audit = binding_audit(spec, tags)
        self.assertTrue(audit["ok"], audit["problems"])
        spec["windows"][0]["objects"].append(
            {"type": "numeric", "x": 10, "y": 500, "w": 100, "h": 30,
             "tag": "不存在的标签", "address": "D0001"})
        audit2 = binding_audit(spec, tags)
        self.assertFalse(audit2["ok"])

    def test_geometry_compare(self):
        spec_objs = [{"type": "numeric", "tag": "温度_32F", "x": 100, "y": 80, "w": 120, "h": 40}]
        readback = [{"type": "numeric", "tag": "温度_32F", "x": 104, "y": 80, "w": 150, "h": 40}]
        r = compare_geometry(spec_objs, readback)
        self.assertFalse(r["ok"])
        self.assertEqual(r["deviations"][0]["fix"], {"x": 100, "w": 120})


class TestProfiles(unittest.TestCase):
    def test_known_profile_values(self):
        p = load_profile("ebpro-497s-mt8106ip")
        self.assertEqual(p["clipboard_header_version"], 495)
        self.assertEqual(p["drivers"]["LS XBM/XBC/XGK CPU DIRECT"], 92)
        self.assertEqual(p["device_type_codes"]["PW_Bit"], 1)
        self.assertEqual(p["device_type_codes"]["MW_Bit"], 2)

    def test_profile_gate_rejects_unknown(self):
        p = load_profile("ebpro-497s-mt8106ip")
        with self.assertRaises(ProfileMismatch):
            check_profile(p, hmi_model="cMT3072X")
        with self.assertRaises(ProfileMismatch):
            load_profile("ebpro-999s-unknown")


class TestOfflineGates(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.dir = Path(self.tmp.name)
        self.template = self.dir / "template.emtp"
        from ebpro_claude.offline.container import ContainerInfo, pack
        info = ContainerInfo(492, 495, "6.10.02.497", 38, 0, True)
        self.template.write_bytes(pack(info, b"SYNTHETIC-EMTP-TEMPLATE" * 64))
        self.spec, _ = make_spec()

    def tearDown(self):
        self.tmp.cleanup()

    def test_lossless_roundtrip(self):
        self.assertTrue(lossless_roundtrip(self.template)["ok"])

    def test_plan_apply_clone(self):
        out = self.dir / "new.emtp"
        plan = make_plan(self.spec, self.template, out)
        result = apply_plan(plan, self.spec)
        self.assertTrue(out.exists())
        self.assertEqual(out.read_bytes(), self.template.read_bytes())
        self.assertTrue(Path(result["spec_manifest"]).exists())

    def test_plan_hash_mismatch_refused(self):
        out = self.dir / "new.emtp"
        plan = make_plan(self.spec, self.template, out)
        self.template.write_bytes(b"CHANGED")
        with self.assertRaises(PlanHashMismatch):
            apply_plan(plan, self.spec)

    def test_no_overwrite_source(self):
        plan = make_plan(self.spec, self.template, self.template)
        with self.assertRaises(ValidationError):
            apply_plan(plan, self.spec)

    def test_overwrite_needs_confirm_and_backs_up(self):
        out = self.dir / "new.emtp"
        out.write_bytes(b"OLD")
        plan = make_plan(self.spec, self.template, out)
        with self.assertRaises(ConfirmationRequired):
            apply_plan(plan, self.spec)
        result = apply_plan(plan, self.spec, overwrite=True)
        self.assertTrue(Path(result["backup"]).exists())

    def test_workspace_and_deliver(self):
        ws = create_workspace(self.dir, "proj1")
        self.assertTrue((Path(ws["workspace"]) / "spec").is_dir())
        spec_file = self.dir / "spec.json"
        spec_file.write_text(json.dumps(self.spec, ensure_ascii=False), encoding="utf-8")
        delivery = deliver_package(self.dir / "delivery",
                                   [self.template, spec_file],
                                   evidence_level="compile",
                                   report={"lint_errors": 0})
        self.assertEqual(delivery["evidence_label"], "官方编译")
        self.assertTrue((self.dir / "delivery" / "SHA256SUMS.txt").exists())
        self.assertTrue((self.dir / "delivery" / "DELIVERY.json").exists())


class FakeEngine:
    """引擎契约替身：模拟 C# 引擎 JSONL 语义。"""
    def __init__(self):
        self.calls = []
        self.current_window = 11

    def available(self):
        return True

    def call(self, method, params=None, timeout=None):
        self.calls.append((method, params))
        if method == "eb_manage_window":
            if params.get("action") == "switch":
                self.current_window = params["windowId"]
            return {"current_window": self.current_window}
        if method == "eb_read_window":
            return {"objects": [{"type": "numeric", "tag": "温度_32F",
                                 "x": 100, "y": 80, "w": 120, "h": 40}]}
        return {"ok": True, "method": method}


class TestTools(unittest.TestCase):
    def setUp(self):
        self.registry = build_registry(engine=FakeEngine())

    def test_tool_count_29(self):
        names = [t["name"] for t in self.registry.list_tools()]
        self.assertEqual(len(names), 29, names)

    def test_doctor_and_capabilities(self):
        self.assertIn("checks", self.registry.call("eb_doctor"))
        caps = self.registry.call("eb_capabilities")
        self.assertEqual(caps["profiles"][0]["name"], "ebpro-497s-mt8106ip")

    def test_destructive_needs_confirm(self):
        with self.assertRaises(ConfirmationRequired):
            self.registry.call("eb_manage_window",
                               {"action": "delete", "window_id": 12})
        ok = self.registry.call("eb_manage_window",
                                {"action": "delete", "window_id": 12, "confirm": True})
        self.assertIn("result", ok)

    def test_switch_window_readback(self):
        r = self.registry.call("eb_manage_window",
                               {"action": "switch", "window_id": 12})
        self.assertEqual(r["result"]["current_window"], 12)

    def test_end_to_end_offline(self):
        with tempfile.TemporaryDirectory() as td:
            td = Path(td)
            tags = self.registry.call("eb_import_tags", {"text": TAGS_CSV})
            alarms = self.registry.call("eb_import_alarms", {"text": ALARMS_CSV})
            built = self.registry.call("eb_build_from_iotable",
                                       {"tags": tags["tags"], "alarms": alarms["alarms"]})
            spec = built["spec"]
            preview = self.registry.call("eb_preview_html",
                                         {"spec": spec, "output_path": str(td / "p.html")})
            self.assertTrue(Path(preview["output_path"]).exists())
            self.assertTrue(self.registry.call("eb_lint", {"spec": spec})["ok"])
            audit = self.registry.call("eb_binding_audit",
                                       {"spec": spec, "tags": tags["tags"]})
            self.assertTrue(audit["ok"], audit["problems"])
            template = td / "template.emtp"
            from ebpro_claude.offline.container import ContainerInfo, pack
            template.write_bytes(pack(ContainerInfo(492, 495, "6.10.02.497", 38, 0, True),
                                      b"SYNTHETIC" * 32))
            gen = self.registry.call("eb_generate_project", {
                "spec": spec, "template_path": str(template),
                "output_path": str(td / "out.emtp")})
            self.assertTrue(Path(gen["output"]).exists())
            delivery = self.registry.call("eb_deliver", {
                "output_dir": str(td / "delivery"),
                "files": [gen["output"], gen["spec_manifest"]],
                "evidence_level": "readback"})
            self.assertEqual(len(delivery["files"]), 2)

    def test_engine_unavailable_structured(self):
        registry = build_registry(engine=EngineClient(engine_path=None))
        with self.assertRaises(EngineUnavailable):
            registry.call("eb_compile", {})


class TestMCPServer(unittest.TestCase):
    def setUp(self):
        self.server = MCPServer(build_registry(engine=FakeEngine()))

    def test_initialize_and_list(self):
        resp = self.server.handle({"jsonrpc": "2.0", "id": 1, "method": "initialize",
                                   "params": {"protocolVersion": "2024-11-05"}})
        self.assertEqual(resp["result"]["serverInfo"]["name"], "EBPro-Muse")
        resp = self.server.handle({"jsonrpc": "2.0", "id": 2, "method": "tools/list"})
        self.assertEqual(len(resp["result"]["tools"]), 29)

    def test_call_and_error_readback(self):
        resp = self.server.handle({"jsonrpc": "2.0", "id": 3, "method": "tools/call",
                                   "params": {"name": "eb_doctor", "arguments": {}}})
        self.assertFalse(resp["result"]["isError"])
        resp = self.server.handle({"jsonrpc": "2.0", "id": 4, "method": "tools/call",
                                   "params": {"name": "eb_manage_window",
                                              "arguments": {"action": "delete", "window_id": 1}}})
        self.assertTrue(resp["result"]["isError"])
        self.assertIn("confirmation_required", resp["result"]["content"][0]["text"])

    def test_protocol_negotiation(self):
        resp = self.server.handle({"jsonrpc": "2.0", "id": 1, "method": "initialize",
                                   "params": {"protocolVersion": "2025-06-18"}})
        self.assertEqual(resp["result"]["protocolVersion"], "2025-06-18")
        resp = self.server.handle({"jsonrpc": "2.0", "id": 1, "method": "initialize",
                                   "params": {"protocolVersion": "1999-01-01"}})
        self.assertEqual(resp["result"]["protocolVersion"], "2024-11-05")

    def test_malformed_messages_do_not_crash(self):
        import io
        self.assertEqual(self.server.handle([1, 2])["error"]["code"], -32600)
        resp = self.server.handle({"jsonrpc": "2.0", "id": 9, "method": "tools/call",
                                   "params": "not-an-object"})
        self.assertEqual(resp["error"]["code"], -32602)
        out = io.StringIO()
        self.server.serve(stdin=io.StringIO("not json\n[1,2]\n"), stdout=out)
        lines = [json.loads(x) for x in out.getvalue().splitlines()]
        self.assertEqual([x["error"]["code"] for x in lines], [-32700, -32600])

    def test_notification_no_response(self):
        self.assertIsNone(self.server.handle(
            {"jsonrpc": "2.0", "method": "notifications/initialized"}))


class TestEngineClientContract(unittest.TestCase):
    def test_mcp_roundtrip_with_fake_engine_process(self):
        with tempfile.TemporaryDirectory() as td:
            fake = Path(td) / "fake_engine.py"
            fake.write_text(
                "import sys, json\n"
                "for line in sys.stdin:\n"
                "    req = json.loads(line)\n"
                "    if 'id' not in req: continue\n"
                "    if req['method'] == 'initialize':\n"
                "        result = {'protocolVersion': '2024-11-05', 'serverInfo': {'name': 'weintek-mcp'}}\n"
                "    else:\n"
                "        result = {'content': [{'type': 'text', 'text': json.dumps({'echo': req['params']['name']})}], 'isError': False}\n"
                "    print(json.dumps({'jsonrpc': '2.0', 'id': req['id'], 'result': result}), flush=True)\n",
                encoding="utf-8")
            client = EngineClient(engine_path=sys.executable, timeout=10)
            import subprocess
            client._proc = subprocess.Popen(
                [sys.executable, str(fake)], stdin=subprocess.PIPE,
                stdout=subprocess.PIPE, text=True, encoding="utf-8", bufsize=1)
            try:
                self.assertEqual(client.call("eb_read_window", {"window_id": 11}),
                                 {"echo": "eb_read_window"})
                self.assertEqual(client.call("eb_ui_click", {"x": 1, "y": 2}),
                                 {"echo": "eb_ui_action"})
            finally:
                client.close()


    def test_engine_timeout_kills_process(self):
        with tempfile.TemporaryDirectory() as td:
            fake = Path(td) / "hang_engine.py"
            fake.write_text("import time\ntime.sleep(60)\n", encoding="utf-8")
            client = EngineClient(engine_path=sys.executable, timeout=1)
            import subprocess
            client._proc = subprocess.Popen(
                [sys.executable, str(fake)], stdin=subprocess.PIPE,
                stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                text=True, encoding="utf-8", bufsize=1)
            proc = client._proc
            with self.assertRaises(EngineUnavailable):
                client.call("eb_read_window", {"window_id": 11})
            self.assertIsNotNone(proc.poll(), "超时后引擎进程应被终止")
            self.assertIsNone(client._proc)


class TestEmtpContainer(unittest.TestCase):
    """容器层：AES 向量、合成工程往返、CArchive 锚点扫描。"""

    def test_aes_fips197_vector(self):
        from ebpro_claude.offline.aes_ecb import (aes128_ecb_decrypt,
                                                  aes128_ecb_encrypt)
        key = bytes.fromhex("000102030405060708090a0b0c0d0e0f")
        pt = bytes.fromhex("00112233445566778899aabbccddeeff")
        ct = aes128_ecb_encrypt(pt, key)
        self.assertEqual(ct.hex(), "69c4e0d86a7b0430d8cdb78070b4c55a")
        self.assertEqual(aes128_ecb_decrypt(ct, key), pt)

    def _synthetic_emtp(self, plain):
        from ebpro_claude.offline.container import ContainerInfo, pack
        info = ContainerInfo(format=492, format2=495, version="6.10.02.497",
                             header_len=38, blob_len=0, encrypted=True)
        return pack(info, plain)

    def test_container_roundtrip_byte_identical(self):
        from ebpro_claude.offline.carchive import encode_cstringw
        from ebpro_claude.offline.container import unpack, verify_roundtrip
        plain = (b"\x80\x01\xd0\x07" + b"\x00" * 64
                 + b"\x1e" + encode_cstringw("温度显示")
                 + b"\x00" * 100 + encode_cstringw("运行总览"))
        data = self._synthetic_emtp(plain)
        self.assertEqual(data[:4], (492).to_bytes(4, "little"))
        self.assertEqual(data[4:7], b"\xff\xfe\xff")
        result = verify_roundtrip(data)
        self.assertTrue(result["ok"], result)
        self.assertEqual(result["container"]["version"], "6.10.02.497")
        self.assertEqual(result["container"]["format2"], 495)
        info, back = unpack(data)
        self.assertEqual(back, plain)

    def test_carchive_scan(self):
        from ebpro_claude.offline.carchive import (encode_cstringw,
                                                   inspect_plaintext,
                                                   scan_cstringw)
        plain = (b"\x1e" + encode_cstringw("温度_32F")
                 + b"\x89PNG\r\n\x1a\n" + b"\x00" * 32)
        strings = scan_cstringw(plain)
        self.assertEqual(strings[0]["text"], "温度_32F")
        self.assertEqual(strings[0]["prev_byte"], 0x1E)
        ins = inspect_plaintext(plain)
        self.assertEqual(ins["resource_counts"].get("PNG"), 1)

    def test_emtp_tools(self):
        from ebpro_claude.offline.carchive import encode_cstringw
        plain = b"\x1d" + encode_cstringw("速度设定") + b"\x00" * 48
        with tempfile.TemporaryDirectory() as td:
            path = Path(td) / "synthetic.emtp"
            path.write_bytes(self._synthetic_emtp(plain))
            registry = build_registry(engine=FakeEngine())
            verify = registry.call("eb_emtp_verify", {"path": str(path)})
            self.assertTrue(verify["ok"])
            inspect = registry.call("eb_emtp_inspect", {"path": str(path)})
            self.assertIn("速度设定", inspect["cstringw_sample"])
            self.assertTrue(registry.call(
                "eb_project_info", {"path": str(path)})["lossless"]["ok"])

    def test_emtp_set_strings_field_edit(self):
        from ebpro_claude.offline.carchive import encode_cstringw
        plain = (encode_cstringw("窗口_011") + b"\x00" * 32
                 + encode_cstringw("窗口_012") + b"\x00" * 32)
        with tempfile.TemporaryDirectory() as td:
            src = Path(td) / "in.emtp"; dst = Path(td) / "out.emtp"
            src.write_bytes(self._synthetic_emtp(plain))
            registry = build_registry(engine=FakeEngine())
            r = registry.call("eb_emtp_set_strings", {
                "path": str(src), "output_path": str(dst),
                "replacements": [{"old": "窗口_011", "new": "运行总览"},
                                 {"old": "窗口_012", "new": "手动操作"}]})
            self.assertTrue(r["roundtrip_ok"])
            self.assertNotEqual(r["before"]["sha256"], r["after"]["sha256"])
            inspect = registry.call("eb_emtp_inspect", {"path": str(dst)})
            self.assertIn("运行总览", inspect["cstringw_sample"])
            with self.assertRaises(Exception):
                registry.call("eb_emtp_set_strings", {
                    "path": str(src), "output_path": str(dst), "overwrite": True,
                    "replacements": [{"old": "不存在", "new": "x"}]})

    def test_diff_emtp_locates_field_change(self):
        from ebpro_claude.offline.carchive import encode_cstringw
        from ebpro_claude.offline.diff import diff_emtp
        plain_a = b"\x00" * 200 + encode_cstringw("窗口_011") + b"\x01" * 200
        plain_b = b"\x00" * 200 + encode_cstringw("运行总览") + b"\x01" * 200
        r = diff_emtp(self._synthetic_emtp(plain_a), self._synthetic_emtp(plain_b))
        self.assertEqual(len(r["changed_regions"]), 1, r)
        self.assertEqual(r["changed_regions"][0]["offset_a"], 203)
        self.assertIn("窗口_011", r["strings_removed"])
        self.assertIn("运行总览", r["strings_added"])


class TestCLI(unittest.TestCase):
    def test_config_flag_wired_and_errors_clean(self):
        from ebpro_claude.__main__ import main
        with tempfile.TemporaryDirectory() as td:
            cfg = Path(td) / "cfg.json"
            cfg.write_text(json.dumps({"workspace_dir": "ws-x"}), encoding="utf-8")
            import contextlib, io
            out = io.StringIO()
            with contextlib.redirect_stdout(out):
                self.assertEqual(main(["doctor", "--config", str(cfg)]), 0)
            self.assertIn("ws-x", out.getvalue())
            out = io.StringIO()
            with contextlib.redirect_stdout(out):
                self.assertEqual(main(["doctor", "--config", str(Path(td) / "nope.json")]), 1)
            self.assertIn("validation_error", out.getvalue())

    def test_lint_failure_exit_code(self):
        from ebpro_claude.__main__ import main
        spec, _ = make_spec()
        spec["windows"][0]["objects"][1]["x"] = 99999
        with tempfile.TemporaryDirectory() as td:
            f = Path(td) / "spec.json"
            f.write_text(json.dumps(spec, ensure_ascii=False), encoding="utf-8")
            import contextlib, io
            with contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(main(["lint", "--spec", str(f)]), 1)


class TestArgumentValidation(unittest.TestCase):
    def setUp(self):
        self.registry = build_registry(engine=FakeEngine())

    def test_missing_required_arg_is_validation_error(self):
        for name, args in (("eb_project_info", {}), ("eb_lint", {}),
                           ("eb_tag_lookup", {"tags": []}),
                           ("eb_import_tags", {}), ("eb_ui_click", {"x": 1})):
            with self.assertRaises(ValidationError, msg=name):
                self.registry.call(name, args)

    def test_wrong_arg_type_is_validation_error(self):
        with self.assertRaises(ValidationError):
            self.registry.call("eb_project_info", {"path": 123})
        with self.assertRaises(ValidationError):
            self.registry.call("eb_manage_window",
                               {"action": "switch", "window_id": True})

    def test_manage_window_action_validated_before_engine(self):
        with self.assertRaises(ValidationError):
            self.registry.call("eb_manage_window", {"action": "bogus"})
        with self.assertRaises(ValidationError):
            self.registry.call("eb_manage_window", {"action": "switch"})

    def test_workspace_name_no_traversal(self):
        with tempfile.TemporaryDirectory() as td:
            with self.assertRaises(ValidationError):
                create_workspace(td, "../escape")

    def test_deliver_duplicate_basename_refused(self):
        with tempfile.TemporaryDirectory() as td:
            td = Path(td)
            (td / "a").mkdir(); (td / "b").mkdir()
            (td / "a" / "x.txt").write_text("a")
            (td / "b" / "x.txt").write_text("b")
            with self.assertRaises(ValidationError):
                deliver_package(td / "out", [str(td / "a" / "x.txt"),
                                             str(td / "b" / "x.txt")])

    def test_backup_same_second_not_overwritten(self):
        with tempfile.TemporaryDirectory() as td:
            src = Path(td) / "proj.emtp"
            src.write_bytes(b"v1")
            r1 = self.registry.call("eb_backup", {"path": str(src)})
            src.write_bytes(b"v2-longer")
            r2 = self.registry.call("eb_backup", {"path": str(src)})
            self.assertNotEqual(r1["backup"], r2["backup"])
            self.assertEqual(Path(r1["backup"]).read_bytes(), b"v1")

    def test_set_strings_occurrence_and_duplicate_guards(self):
        from ebpro_claude.offline.carchive import encode_cstringw
        from ebpro_claude.offline.container import ContainerInfo, pack
        plain = encode_cstringw("窗口_011") + b"\x00" * 32
        data = pack(ContainerInfo(492, 495, "6.10.02.497", 38, 0, True), plain)
        with tempfile.TemporaryDirectory() as td:
            src = Path(td) / "in.emtp"; src.write_bytes(data)
            with self.assertRaises(ValidationError):
                self.registry.call("eb_emtp_set_strings", {
                    "path": str(src), "output_path": str(Path(td) / "o.emtp"),
                    "replacements": [{"old": "窗口_011", "new": "x", "occurrence": 5}]})
            with self.assertRaises(ValidationError):
                self.registry.call("eb_emtp_set_strings", {
                    "path": str(src), "output_path": str(Path(td) / "o.emtp"),
                    "replacements": [{"old": "窗口_011", "new": "x"},
                                     {"old": "窗口_011", "new": "y"}]})


if __name__ == "__main__":
    unittest.main()
