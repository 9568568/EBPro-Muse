"""工具层：工程/点表/画面/界面兜底/检查五组，共 29 个工具（TECH 第 5 节）。

离线工具在 Python 内真实执行；在线工具经 engine_client 调 C# 引擎，
引擎缺失时结构化报错。每工具执行后附回读/证据等级。
破坏性操作（删窗/清窗）必须显式确认参数（门禁 8）。
"""
import json
import platform
import shutil
import sys
from pathlib import Path

from .. import __version__
from ..config import load_config
from ..engine_client import EngineClient
from ..errors import ConfirmationRequired, EBProError, ValidationError
from ..iotable import import_alarms, import_tags, lookup_tag
from ..lint import binding_audit, compare_geometry, lint_spec
from ..offline import (analyze_project, apply_plan, create_workspace,
                       deliver_package, lossless_roundtrip, make_plan)
from ..profiles import check_profile, list_profiles, load_profile
from ..spec import Spec, build_five_page_spec, render_preview_html, validate_object


def _obj(props=None, required=None):
    return {"type": "object", "properties": props or {},
            "required": required or [], "additionalProperties": True}


_S = {"type": "string"}
_SPEC = {"type": "object", "description": "规格 JSON（唯一源）"}


class ToolRegistry:
    def __init__(self, config=None, engine=None):
        self.config = config or load_config()
        self.engine = engine or EngineClient(
            self.config.get("engine_path"), self.config.get("engine_timeout", 60))
        self._tools = {}
        self._register_all()

    # ---------- 注册与分发 ----------
    def _add(self, name, group, description, schema, handler):
        self._tools[name] = {"name": name, "group": group,
                             "description": description,
                             "inputSchema": schema, "handler": handler}

    def list_tools(self):
        return [{"name": t["name"], "description": f"[{t['group']}] {t['description']}",
                 "inputSchema": t["inputSchema"]}
                for t in self._tools.values()]

    def call(self, name, arguments=None):
        tool = self._tools.get(name)
        if tool is None:
            raise ValidationError(f"未知工具 {name!r}",
                                  {"available": sorted(self._tools)})
        arguments = arguments or {}
        if not isinstance(arguments, dict):
            raise ValidationError(f"工具 {name} 参数必须是 JSON 对象")
        schema = tool["inputSchema"]
        missing = [k for k in schema.get("required", []) if arguments.get(k) is None]
        if missing:
            raise ValidationError(f"工具 {name} 缺必填参数: {missing}",
                                  {"required": schema.get("required", [])})
        _types = {"string": str, "integer": int, "number": (int, float),
                  "boolean": bool, "array": list, "object": dict}
        for key, spec in schema.get("properties", {}).items():
            value = arguments.get(key)
            want = _types.get(spec.get("type"))
            if value is None or want is None:
                continue
            if isinstance(value, bool) and spec.get("type") != "boolean":
                raise ValidationError(f"工具 {name} 参数 {key} 类型应为 {spec['type']}")
            if not isinstance(value, want):
                raise ValidationError(
                    f"工具 {name} 参数 {key} 类型应为 {spec['type']}，得到 {type(value).__name__}")
        result = tool["handler"](arguments)
        if isinstance(result, dict):
            result.setdefault("tool", name)
        return result

    def _engine_call(self, method, params):
        return {"result": self.engine.call(method, params),
                "evidence_level": "readback"}

    def _profile(self, args, spec=None):
        name = args.get("profile") or (spec or {}).get("profile") or self.config["profile"]
        return load_profile(name)

    # ---------- 工程组 ----------
    def _register_all(self):
        A = self._add
        # 工程组（11）
        A("eb_project_info", "工程", "工程文件信息：大小/哈希/无损往返状态",
          _obj({"path": _S}, ["path"]), self._project_info)
        A("eb_manage_window", "工程", "窗口管理：建窗/切窗/删窗（删窗须 confirm=true），切窗回读窗口号核对",
          _obj({"action": {"type": "string",
                           "enum": ["create", "switch", "delete", "clear"]},
                "window_id": {"type": "integer"}, "confirm": {"type": "boolean"}},
               ["action"]), self._manage_window)
        A("eb_paste_objects", "工程", "元件批量粘贴：剪贴板原生格式零偏移直贴（引擎 v1.9 元件含 word_lamp/word_switch/option_list、读写分离、安全启用），粘前校验、粘后读回比对",
          _obj({"window_id": {"type": "integer"}, "objects": {"type": "array"},
                "spec": _SPEC, "plc_device": _S,
                "clear_canvas_first": {"type": "boolean"}}, ["window_id"]),
          self._paste_objects)
        A("eb_read_window", "工程", "读回窗口全部元件属性（坐标/地址/权限/互锁）",
          _obj({"window_id": {"type": "integer"}}), self._read_window)
        A("eb_compile", "工程", "调用官方 EBPro 编译当前打开工程，回读错误/警告清单",
          _obj({"save_first": {"type": "boolean"},
                "close_dialog_after": {"type": "boolean"},
                "screenshot_path": _S}), self._compile)
        A("eb_simulate", "工程", "离线模拟启动并截图（mode=start_and_capture/start_only/stop）",
          _obj({"mode": {"type": "string",
                         "enum": ["start_and_capture", "start_only", "stop"]},
                "screenshot_path": _S,
                "close_after_capture": {"type": "boolean"}}), self._simulate)
        A("eb_screenshot", "工程", "截取 EBPro 当前窗口",
          _obj({}), lambda a: self._engine_call("eb_screenshot", a))
        A("eb_backup", "工程", "备份工程文件（带时间戳副本+哈希）",
          _obj({"path": _S, "backup_dir": _S}, ["path"]), self._backup)
        A("eb_generate_project", "工程", "离线生成工程：模板克隆+plan/apply+哈希门禁，输出新文件",
          _obj({"spec": _SPEC, "template_path": _S, "output_path": _S,
                "plan": {"type": "object"}, "overwrite": {"type": "boolean"},
                "plan_only": {"type": "boolean"}},
               ["spec", "template_path", "output_path"]), self._generate_project)
        A("eb_workspace_create", "工程", "创建隔离工作区（project/spec/iotable/reports/screenshots）",
          _obj({"name": _S, "base_dir": _S}, ["name"]), self._workspace_create)
        A("eb_deliver", "工程", "打包交付：文件+SHA256 清单+证据等级标注",
          _obj({"output_dir": _S, "files": {"type": "array"},
                "evidence_level": _S, "report": {"type": "object"}},
               ["output_dir", "files"]), self._deliver)
        A("eb_emtp_inspect", "工程", ".emtp/.cmtp 反编译剖视：容器头/AES 解密/CArchive 字符串与内嵌资源扫描",
          _obj({"path": _S, "sample": {"type": "integer"}}, ["path"]), self._emtp_inspect)
        A("eb_emtp_verify", "工程", ".emtp/.cmtp 无损往返自检：解包->打包与原文件逐字节比对（门禁 1）",
          _obj({"path": _S}, ["path"]), self._emtp_verify)
        A("eb_emtp_set_strings", "工程", ".emtp 字段级改写：解密->替换 CStringW 字段（如窗口标题）->重新打包，改前/改后往返+回读校验",
          _obj({"path": _S, "output_path": _S, "replacements": {"type": "array"},
                "overwrite": {"type": "boolean"}},
               ["path", "output_path", "replacements"]), self._emtp_set_strings)
        # 点表组（4）
        A("eb_import_tags", "点表", "导入地址标签 CSV/Excel，含 _32U/_32F 格式推断与重名检查",
          _obj({"path": _S, "text": _S}), lambda a: import_tags(a.get("path"), a.get("text")))
        A("eb_import_alarms", "点表", "导入报警/事件表",
          _obj({"path": _S, "text": _S}), lambda a: import_alarms(a.get("path"), a.get("text")))
        A("eb_tag_lookup", "点表", "查标签，查不到给近名候选防选错",
          _obj({"tags": {"type": "array"}, "name": _S}, ["tags", "name"]),
          lambda a: lookup_tag(a["tags"], a["name"]))
        A("eb_binding_audit", "点表", "绑定审计：元件地址与标签表逐项核对，防错绑漏绑",
          _obj({"spec": _SPEC, "tags": {"type": "array"}}, ["spec", "tags"]),
          lambda a: binding_audit(Spec(a["spec"]).to_dict(), a["tags"]))
        # 画面组（4）
        A("eb_preview_html", "画面", "规格生成 HTML 预览（先看后做）",
          _obj({"spec": _SPEC, "output_path": _S}, ["spec"]), self._preview)
        A("eb_build_from_iotable", "画面", "点表生成五页默认布局规格",
          _obj({"tags": {"type": "array"}, "alarms": {"type": "array"},
                "profile": _S, "hmi_model": _S}, ["tags"]), self._build_from_iotable)
        A("eb_capture_template", "画面", "抓取 EBPro 当前选中控件为母版存入 engine/templates（不猜编码）",
          _obj({"object_type": _S, "template_name": _S, "note": _S}),
          self._capture_template)
        A("eb_calibrate_geometry", "画面", "A/B/A 对照学习坐标换算；或规格与读回几何比对出修正清单",
          _obj({"spec_objects": {"type": "array"}, "readback_objects": {"type": "array"},
                "tolerance": {"type": "number"}}), self._calibrate)
        # 界面兜底组（4）
        _ui_schemas = {
            "eb_ui_screenshot": _obj({}),
            "eb_ui_click": _obj({"x": {"type": "integer"}, "y": {"type": "integer"}},
                                ["x", "y"]),
            "eb_ui_type": _obj({"text": _S}, ["text"]),
            "eb_ui_hotkey": _obj({"keys": _S}, ["keys"]),
        }
        for name, desc in (("eb_ui_screenshot", "界面截图兜底"),
                           ("eb_ui_click", "坐标点击兜底（点击后回截图）"),
                           ("eb_ui_type", "键盘输入兜底"),
                           ("eb_ui_hotkey", "快捷键兜底")):
            A(name, "界面兜底", desc, _ui_schemas[name],
              (lambda n: lambda a: self._engine_call(n, a))(name))
        # 检查组（3）
        A("eb_lint", "检查", "规格 lint：越界/重叠/地址非法/背景状态号误引",
          _obj({"spec": _SPEC}, ["spec"]), self._lint)
        A("eb_doctor", "检查", "环境自检：Python/档案/引擎/EBPro 版本匹配",
          _obj({}), self._doctor)
        A("eb_capabilities", "检查", "机器可读能力表：档案/机型/驱动/控件/证据等级",
          _obj({}), self._capabilities)

    # ---------- 处理函数 ----------
    def _project_info(self, a):
        info = analyze_project(a["path"])
        info["lossless"] = lossless_roundtrip(a["path"])
        return info

    def _manage_window(self, a):
        action = a["action"]
        if action not in ("create", "switch", "delete", "clear"):
            raise ValidationError(
                f"未知窗口操作 {action!r}（支持 create/switch/delete/clear）")
        if action in ("switch", "delete", "clear") and a.get("window_id") is None:
            raise ValidationError(f"{action} 窗口须指定 window_id")
        if action in ("delete", "clear") and not a.get("confirm"):
            raise ConfirmationRequired(
                f"{action} 窗口是破坏性操作，须显式 confirm=true（门禁 8）；清窗默认保留背景图",
                {"action": action, "window_id": a.get("window_id")})
        if action == "clear":
            # 上游引擎无 clear 动作：切窗后全选+删除（Win32 命令 26220/26223，未实机验证）
            self.engine.call("eb_manage_window",
                             {"action": "switch", "windowId": a["window_id"]})
            self.engine.call("eb_ui_action",
                             {"action": "win32_command", "commandId": 26220})
            result = self.engine.call(
                "eb_ui_action", {"action": "win32_command", "commandId": 26223})
            return {"result": result, "evidence_level": "readback",
                    "note": "清窗经全选+删除命令实现，未实机验证；背景图是否保留须读回确认"}
        params = {"action": action}
        if a.get("window_id") is not None:
            params["windowId"] = a["window_id"]
        result = self.engine.call("eb_manage_window", params)
        # 切窗回读窗口号核对，防粘错窗
        if action == "switch" and isinstance(result, dict):
            current = result.get("current_window", result.get("activeWindowId"))
            if current is not None and current != a.get("window_id"):
                raise EBProError(
                    f"切窗核对失败：目标 W{a.get('window_id')}，实际当前 W{current}，停止后续粘贴")
        return {"result": result, "evidence_level": "readback"}

    def _paste_objects(self, a):
        objects = a.get("objects")
        plc_device = a.get("plc_device")
        if objects is None and a.get("spec"):
            spec = Spec(a["spec"]).to_dict()
            win = next((w for w in spec["windows"] if w["id"] == a["window_id"]), None)
            if win is None:
                raise ValidationError(f"规格中无窗口 W{a['window_id']}")
            objects = [o for o in win["objects"] if o["type"] != "background"]
            profile = self._profile(a, spec)
            check_profile(profile, spec["hmi"].get("model"),
                          (spec.get("devices") or [{}])[0].get("name"),
                          sorted({o["type"] for o in objects}))
            plc_device = plc_device or (spec.get("devices") or [{}])[0].get("name") \
                or next(iter(profile.get("drivers", {})), None)
        if not objects:
            raise ValidationError("无可粘贴元件（传 objects 或 spec+window_id）")
        # 粘前校验：几何锁死 + 引擎 v1.9 字段（多状态/读写分离/安全启用）
        problems = [p for o in objects for p in validate_object(o)]
        if problems:
            raise ValidationError("元件校验失败，拒绝粘贴", {"problems": problems})
        if plc_device is None:
            profile = self._profile(a)
            plc_device = next(iter(profile.get("drivers", {})), None)
        # 上游引擎粘贴到当前活动窗：先切窗再粘（windowId 为引擎参数名）
        self.engine.call("eb_manage_window",
                         {"action": "switch", "windowId": a["window_id"]})
        params = {"objects": objects,
                  "clearCanvasFirst": bool(a.get("clear_canvas_first"))}
        if plc_device:
            params["plcDeviceName"] = plc_device
        result = self.engine.call("eb_paste_objects", params)
        out = {"result": result, "pasted": len(objects), "evidence_level": "readback"}
        # 粘后读回比对（全属性解码）
        try:
            readback = self.engine.call("eb_read_window",
                                        {"windowId": a["window_id"]})
            rb_objects = readback.get("objects", []) if isinstance(readback, dict) else []
            out["geometry_check"] = compare_geometry(objects, rb_objects)
            out["readback_objects"] = rb_objects
        except EBProError as e:
            out["geometry_check"] = {"ok": False, "note": f"读回失败: {e.message}"}
        return out

    def _read_window(self, a):
        params = {}
        if a.get("window_id") is not None:
            params["windowId"] = a["window_id"]
        return self._engine_call("eb_read_window", params)

    def _compile(self, a):
        params = {}
        if a.get("save_first") is not None:
            params["saveFirst"] = a["save_first"]
        if a.get("close_dialog_after") is not None:
            params["closeDialogAfter"] = a["close_dialog_after"]
        if a.get("screenshot_path"):
            params["screenshotPath"] = a["screenshot_path"]
        return self._engine_call("eb_compile", params)

    def _simulate(self, a):
        params = {"mode": a.get("mode") or "start_and_capture"}
        if a.get("screenshot_path"):
            params["screenshotPath"] = a["screenshot_path"]
        if a.get("close_after_capture") is not None:
            params["closeAfterCapture"] = a["close_after_capture"]
        return self._engine_call("eb_simulate", params)

    def _capture_template(self, a):
        name = a.get("template_name") or a.get("object_type")
        if not name:
            raise ValidationError("eb_capture_template 须提供 template_name（或 object_type）")
        return self._engine_call("eb_capture_template", {"templateName": name})

    def _backup(self, a):
        src = Path(a["path"])
        if not src.exists():
            raise ValidationError(f"工程文件不存在: {a['path']}")
        import time
        dst_dir = Path(a.get("backup_dir") or src.parent)
        dst_dir.mkdir(parents=True, exist_ok=True)
        stamp = time.strftime('%Y%m%d%H%M%S')
        dst = dst_dir / f"{src.stem}.bak-{stamp}{src.suffix}"
        n = 1
        while dst.exists():  # 同秒重复备份不覆盖上一份
            n += 1
            dst = dst_dir / f"{src.stem}.bak-{stamp}-{n}{src.suffix}"
        shutil.copy2(src, dst)
        from ..offline import sha256_file
        return {"backup": str(dst), "sha256": sha256_file(dst), "size": dst.stat().st_size}

    def _generate_project(self, a):
        spec = Spec(a["spec"]).to_dict()
        profile = self._profile(a, spec)
        check_profile(profile, spec["hmi"].get("model"),
                      (spec.get("devices") or [{}])[0].get("name"),
                      sorted({o["type"] for w in spec["windows"] for o in w["objects"]}))
        lint = lint_spec(spec, profile)
        if not lint["ok"]:
            raise ValidationError("lint 未通过，拒绝生成（先修规格）", {"lint": lint})
        plan = a.get("plan") or make_plan(spec, a["template_path"], a["output_path"])
        if a.get("plan_only"):
            return {"plan": plan, "lint": lint, "note": "plan_only：确认后带 plan 再次调用执行 apply"}
        result = apply_plan(plan, spec, overwrite=bool(a.get("overwrite")))
        result["plan"] = plan
        result["lint"] = lint
        return result

    def _emtp_inspect(self, a):
        from ..offline import inspect_plaintext, unpack
        data = Path(a["path"]).read_bytes() if Path(a["path"]).exists() else None
        if data is None:
            raise ValidationError(f"工程文件不存在: {a['path']}")
        info, plain = unpack(data)
        result = {"path": a["path"], "container": info.to_dict(),
                  **inspect_plaintext(plain, sample=a.get("sample", 50))}
        return result

    def _emtp_verify(self, a):
        from ..offline import verify_roundtrip
        p = Path(a["path"])
        if not p.exists():
            raise ValidationError(f"工程文件不存在: {a['path']}")
        return {"path": a["path"], **verify_roundtrip(p.read_bytes())}

    def _emtp_set_strings(self, a):
        from ..offline.edit import replace_cstringw_fields
        src, dst = Path(a["path"]), Path(a["output_path"])
        if not src.exists():
            raise ValidationError(f"工程文件不存在: {a['path']}")
        if src.resolve() == dst.resolve() and not a.get("overwrite"):
            raise ConfirmationRequired("输出与源工程相同，覆盖须显式 overwrite=true")
        if dst.exists() and src.resolve() != dst.resolve() and not a.get("overwrite"):
            raise ConfirmationRequired(f"输出已存在: {dst}，覆盖须显式 overwrite=true")
        new_data, report = replace_cstringw_fields(src.read_bytes(), a["replacements"])
        dst.parent.mkdir(parents=True, exist_ok=True)
        dst.write_bytes(new_data)
        return {"output": str(dst), **report}

    def _workspace_create(self, a):
        return create_workspace(a.get("base_dir") or self.config["workspace_dir"], a["name"])

    def _deliver(self, a):
        return deliver_package(a["output_dir"], a["files"],
                               a.get("evidence_level", "readback"), a.get("report"))

    def _preview(self, a):
        spec = Spec(a["spec"]).to_dict()
        html_text = render_preview_html(spec)
        out = {"html": html_text, "windows": len(spec["windows"])}
        if a.get("output_path"):
            p = Path(a["output_path"])
            p.parent.mkdir(parents=True, exist_ok=True)
            p.write_text(html_text, encoding="utf-8")
            out["output_path"] = str(p)
            out.pop("html")
        return out

    def _build_from_iotable(self, a):
        profile = self._profile(a)
        result = build_five_page_spec(
            a["tags"], a.get("alarms"), profile=profile["name"],
            hmi_model=a.get("hmi_model") or profile["hmi_models"][0],
            width=profile["screen"]["width"], height=profile["screen"]["height"])
        Spec(result["spec"])  # 生成规格自校验
        return result

    def _calibrate(self, a):
        if a.get("spec_objects") is not None and a.get("readback_objects") is not None:
            return compare_geometry(a["spec_objects"], a["readback_objects"],
                                    a.get("tolerance", 0))
        return self._engine_call("eb_calibrate_geometry", a)

    def _lint(self, a):
        spec = Spec(a["spec"]).to_dict()
        return lint_spec(spec, self._profile(a, spec))

    def _doctor(self, a):
        profiles = list_profiles()
        checks = [
            {"name": "python", "ok": sys.version_info >= (3, 12),
             "detail": f"Python {platform.python_version()}（需要 3.12+）"},
            {"name": "platform", "ok": True,
             "detail": f"{platform.system()} {platform.release()}"
                       + ("" if platform.system() == "Windows" else "（在线操作需 Windows+EBPro，离线工具可用）")},
            {"name": "profiles", "ok": bool(profiles),
             "detail": f"已载入档案: {[p['name'] for p in profiles]}"},
            {"name": "engine_source", "ok": _engine_source_ok(),
             "detail": _engine_source_detail()},
            {"name": "engine", "ok": self.engine.available(),
             "detail": f"C# 引擎: {getattr(self.engine, 'engine_path', None) or '未找到 engine/WeintekMcp.exe（在线工具不可用，离线工具不受影响；获取/构建见 engine/README.md）'}"},
        ]
        return {"ok": all(c["ok"] for c in checks if c["name"] != "engine"),
                "version": __version__, "checks": checks,
                "config": {k: v for k, v in self.config.items() if not k.startswith("_")}}

    def _capabilities(self, a):
        return {
            "name": "EBPro-Muse", "version": __version__,
            "routes": {"offline": "模板克隆生成+plan/apply+门禁（主路线）",
                       "online": "C# 引擎剪贴板粘贴/切窗/读回/编译/模拟（辅路线）"},
            "profiles": [{k: p.get(k) for k in
                          ("name", "ebpro_version", "hmi_models", "drivers",
                           "object_types", "evidence")} for p in list_profiles()],
            "engine": {"upstream": "hanlele888/weintek-mcp v1.9.0 (MIT, vendored)",
                       "source": "engine/src/WeintekMcp", "templates": "engine/templates",
                       "profile": "engine/PROFILE-497S.md",
                       "verified_on_profile": False,
                       "note": "497s+MT8106iP+LS 组合未实机验证（构建/粘贴/编译/模拟待 Windows）"},
            "unsupported": ["cMT 系列（格式不同，抓包验证前不支持）",
                            "未抓包验证的驱动/控件（profile 限定拒绝）",
                            "自动下载到屏（工程师手动）"],
            "tools": sorted(self._tools),
            "evidence_levels": ["readback 读回", "compile 官方编译",
                                "simulate 离线模拟", "field 实机"],
        }


def _engine_dir():
    return Path(__file__).resolve().parent.parent.parent / "engine"


def _engine_source_ok():
    d = _engine_dir()
    return (d / "src" / "WeintekMcp" / "WeintekMcp.csproj").exists() and \
        len(list((d / "templates").glob("*.bin"))) >= 13


def _engine_source_detail():
    d = _engine_dir()
    n = len(list((d / "templates").glob("*.bin"))) if (d / "templates").exists() else 0
    return (f"引擎源码 engine/src（上游 v1.9.0 vendored）+ 母版 {n} 个；"
            "Windows 构建见 engine/README.md，未构建时在线工具不可用")


def build_registry(config=None, engine=None):
    return ToolRegistry(config=config, engine=engine)
