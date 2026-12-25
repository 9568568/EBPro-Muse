"""规格 JSON 模型（唯一源）。几何锁死：x/y/w/h 全部绝对值，不随文字变形。"""
import copy

from ..errors import ValidationError

OBJECT_TYPES = {"numeric", "bit_lamp", "toggle_switch", "function_key",
                "text", "alarm_display", "background"}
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
            t = o.get("type")
            if t not in OBJECT_TYPES:
                problems.append(f"窗口 {wid} 未知控件类型 {t!r}")
            for k in GEOMETRY_KEYS:
                v = o.get(k)
                if not isinstance(v, (int, float)) or isinstance(v, bool):
                    problems.append(f"窗口 {wid} {t} 几何 {k} 必须是绝对数值（几何锁死），得到 {v!r}")
            if isinstance(o.get("w"), (int, float)) and o["w"] <= 0:
                problems.append(f"窗口 {wid} {t} 宽 w 必须 > 0")
            if isinstance(o.get("h"), (int, float)) and o["h"] <= 0:
                problems.append(f"窗口 {wid} {t} 高 h 必须 > 0")
    if problems:
        raise ValidationError("规格校验失败", {"problems": problems})
    return True
