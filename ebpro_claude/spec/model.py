"""规格 JSON 模型（唯一源）。几何锁死：x/y/w/h 全部绝对值，不随文字变形。"""
import copy

from ..errors import ValidationError

OBJECT_TYPES = {"numeric", "bit_lamp", "toggle_switch", "function_key",
                "text", "alarm_display", "background",
                # 引擎 v1.9.0 原生元件（上游已实机验证；497s/LS 档案未验证，见 engine/PROFILE-497S.md）
                "rect", "set_bit", "word_lamp", "word_switch", "option_list",
                "ascii", "func_key"}

# 引擎 EbObjectSpec 字段校验（与 engine/src/.../Models/EbModels.cs 对齐）
_STR_FIELDS = ("device", "addrType", "address", "writeDevice", "writeAddrType",
               "writeAddress", "enableDevice", "enableAddrType", "enableAddress",
               "securityClass", "text", "text1", "description", "template")
_ENUM_FIELDS = {"switchMode": {"on", "off", "toggle", "momentary"},
                "disableBehavior": {"hide", "gray", "disable"},
                "listStyle": {"dropdown", "list"},
                "funcMode": {"change", "common", "popup", "close", "back"}}
_BOOL_FIELDS = ("enableWhenOff", "hideWhenNoAuth", "readOnly", "usePicture",
                "dynamicLimit")


def validate_object(o):
    """单元件校验：几何锁死 + 引擎 v1.9 字段（多状态/读写分离/安全启用）。返回问题列表。"""
    problems = []
    if not isinstance(o, dict):
        return [f"元件必须是 JSON 对象，得到 {type(o).__name__}"]
    t = o.get("type")
    if t not in OBJECT_TYPES:
        problems.append(f"未知控件类型 {t!r}")
    for k in GEOMETRY_KEYS:
        v = o.get(k)
        if not isinstance(v, (int, float)) or isinstance(v, bool):
            problems.append(f"{t} 几何 {k} 必须是绝对数值（几何锁死），得到 {v!r}")
    if isinstance(o.get("w"), (int, float)) and o["w"] <= 0:
        problems.append(f"{t} 宽 w 必须 > 0")
    if isinstance(o.get("h"), (int, float)) and o["h"] <= 0:
        problems.append(f"{t} 高 h 必须 > 0")
    for k in _STR_FIELDS:
        if k in o and o[k] is not None and not isinstance(o[k], str):
            problems.append(f"{t}.{k} 必须是字符串")
    for k, allowed in _ENUM_FIELDS.items():
        if o.get(k) is not None and o[k] not in allowed:
            problems.append(f"{t}.{k} 须为 {sorted(allowed)} 之一，得到 {o[k]!r}")
    for k in _BOOL_FIELDS:
        if k in o and not isinstance(o[k], bool):
            problems.append(f"{t}.{k} 必须是布尔值")
    if t in ("word_lamp", "word_switch"):
        states = o.get("states")
        if states is not None and (not isinstance(states, list)
                                   or not 2 <= len(states) <= 64
                                   or not all(isinstance(x, str) for x in states)):
            problems.append(f"{t}.states 须为 2..64 个状态文字的字符串数组")
    if t == "option_list":
        items = o.get("items")
        if items is not None and (not isinstance(items, list)
                                  or not 1 <= len(items) <= 64
                                  or not all(isinstance(x, str) for x in items)):
            problems.append("option_list.items 须为 1..64 个选项文字的字符串数组")
    if o.get("writeAddress") and t not in ("toggle_switch", "word_switch"):
        problems.append(f"{t} 不支持读写分离 writeAddress（仅 toggle_switch/word_switch）")
    return problems
GEOMETRY_KEYS = ("x", "y", "w", "h")


class Spec:
    """规格文档的薄封装：校验 + 序列化，预览/生成/lint/读回比对共用。"""

    def __init__(self, data):
        self.data = copy.deepcopy(data)
        validate_spec(self.data)

    @classmethod
    def from_dict(cls, data):
        return cls(data)

    def to_dict(self):
        return copy.deepcopy(self.data)

    @property
    def profile_name(self):
        return self.data.get("profile", "ebpro-497s-mt8106ip")

    @property
    def hmi(self):
        return self.data.get("hmi", {})

    @property
    def windows(self):
        return self.data.get("windows", [])

    def object_types(self):
        return sorted({o["type"] for w in self.windows for o in w.get("objects", [])})

    def bound_tags(self):
        return [o["tag"] for w in self.windows for o in w.get("objects", []) if o.get("tag")]


def validate_spec(data):
    problems = []
    if not isinstance(data, dict):
        raise ValidationError("规格必须是 JSON 对象")
    hmi = data.get("hmi") or {}
    for k in ("model", "width", "height"):
        if k not in hmi:
            problems.append(f"hmi.{k} 缺失")
    seen_windows = set()
    for w in data.get("windows", []):
        wid = w.get("id")
        if wid is None:
            problems.append("窗口缺 id")
        elif not isinstance(wid, int) or isinstance(wid, bool):
            problems.append(f"窗口 id 必须是整数，得到 {wid!r}")
        elif wid in seen_windows:
            problems.append(f"窗口 id 重复: {wid}")
        seen_windows.add(wid)
        for o in w.get("objects", []):
            problems.extend(f"窗口 {wid} {p}" for p in validate_object(o))
    if problems:
        raise ValidationError("规格校验失败", {"problems": problems})
    return True
