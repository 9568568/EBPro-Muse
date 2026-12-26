"""规格 JSON 模型（唯一源）。几何锁死：x/y/w/h 全部绝对值，不随文字变形。"""
import copy

from ..errors import ValidationError

OBJECT_TYPES = {"numeric", "bit_lamp", "toggle_switch", "function_key",
                "text", "alarm_display", "background",
                # 引擎 v1.9.0 新增
                "word_lamp", "word_switch", "option_list", "set_bit",
                "ascii", "rect", "func_key"}
STATE_TYPES = {"bit_lamp", "word_lamp", "word_switch", "set_bit", "toggle_switch"}
WRITE_TYPES = {"word_switch", "toggle_switch", "set_bit", "numeric", "option_list"}
LIST_STYLES = {"dropdown", "list"}
SWITCH_MODES = {"momentary", "toggle", "set_on", "set_off", "pulse"}
DISABLE_BEHAVIORS = {"gray", "hide", "disable"}


def validate_object(o):
    """单控件校验，返回问题列表（空=通过）。引擎 v1.9.0 字段口径。"""
    problems = []
    if not isinstance(o, dict):
        return ["控件必须是 JSON 对象"]
    t = o.get("type")
    if t not in OBJECT_TYPES:
        problems.append(f"未知控件类型 {t!r}")
    for k in GEOMETRY_KEYS:
        v = o.get(k)
        if not isinstance(v, (int, float)) or isinstance(v, bool):
            problems.append(f"{t} 几何 {k} 必须是绝对数值，得到 {v!r}")
    if "states" in o or t in ("word_lamp", "word_switch"):
        states = o.get("states")
        if not isinstance(states, list) or len(states) < 2:
            problems.append(f"{t} states 必须是至少 2 项的列表")
    if t == "option_list":
        items = o.get("items")
        if not isinstance(items, list) or not items:
            problems.append("option_list items 必须是非空列表")
        if o.get("listStyle") is not None and o["listStyle"] not in LIST_STYLES:
            problems.append(f"option_list listStyle 不支持: {o['listStyle']!r}")
    if o.get("switchMode") is not None and o["switchMode"] not in SWITCH_MODES:
        problems.append(f"switchMode 不支持: {o['switchMode']!r}")
    if o.get("disableBehavior") is not None and o["disableBehavior"] not in DISABLE_BEHAVIORS:
        problems.append(f"disableBehavior 不支持: {o['disableBehavior']!r}")
    if o.get("writeAddress") is not None and t not in WRITE_TYPES:
        problems.append(f"{t} 不支持 writeAddress（仅开关/数值/选项类）")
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
        elif wid in seen_windows:
            problems.append(f"窗口 id 重复: {wid}")
        seen_windows.add(wid)
        for o in w.get("objects", []):
            t = o.get("type")
            for prob in validate_object(o):
                problems.append(f"窗口 {wid} {prob}")
            if isinstance(o.get("w"), (int, float)) and o["w"] <= 0:
                problems.append(f"窗口 {wid} {t} 宽 w 必须 > 0")
            if isinstance(o.get("h"), (int, float)) and o["h"] <= 0:
                problems.append(f"窗口 {wid} {t} 高 h 必须 > 0")
    if problems:
        raise ValidationError("规格校验失败", {"problems": problems})
    return True
