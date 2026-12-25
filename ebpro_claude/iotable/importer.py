"""点表导入：CSV（标准库）/ Excel（openpyxl/xlrd 可选）。
标签含 _32U/_32F 后缀时推断 32 位格式；近名防错在 lookup_tag。
"""
import csv
import difflib
import io
import re
from pathlib import Path

from ..errors import ValidationError

# EBPro 地址标签常见列名（中英别名）
_NAME_KEYS = ("name", "tag", "label", "名称", "标签", "地址标签")
_ADDR_KEYS = ("address", "addr", "地址", "寄存器")
_DEVICE_KEYS = ("device", "设备", "驱动")
_TYPE_KEYS = ("type", "data_type", "数据类型", "格式")
_DESC_KEYS = ("description", "desc", "comment", "说明", "注释", "备注")


def infer_format(tag_name, declared=None):
    """_32U -> 32-bit Unsigned，_32F -> 32-bit Float；显式声明优先。"""
    if declared:
        return declared
    if tag_name.endswith("_32U"):
        return "32-bit Unsigned"
    if tag_name.endswith("_32F"):
        return "32-bit Float"
    if tag_name.endswith("_16U"):
        return "16-bit Unsigned"
    return None


def _pick(row, keys):
    lower = {str(k).strip().lower(): v for k, v in row.items() if k is not None}
    for k in keys:
        v = lower.get(k.lower())
        if v not in (None, ""):
            return str(v).strip()
    return ""


def _read_rows(path=None, text=None):
    if text is None and not path:
        raise ValidationError("点表导入须提供 path（文件路径）或 text（CSV 文本）其一")
    if text is not None:
        return list(csv.DictReader(io.StringIO(text)))
    p = Path(path)
    if not p.exists():
        raise ValidationError(f"点表文件不存在: {path}")
    suffix = p.suffix.lower()
    if suffix in (".csv", ".txt"):
        raw = p.read_bytes()
        for enc in ("utf-8-sig", "gbk"):
            try:
                return list(csv.DictReader(io.StringIO(raw.decode(enc))))
            except UnicodeDecodeError:
                continue
        raise ValidationError(f"点表编码无法识别（试过 utf-8/gbk）: {path}")
    if suffix == ".xlsx":
        try:
            import openpyxl
        except ImportError:
            raise ValidationError("读 .xlsx 需要 openpyxl：pip install openpyxl，或另存为 CSV")
        wb = openpyxl.load_workbook(p, read_only=True, data_only=True)
        ws = wb.active
        rows = list(ws.iter_rows(values_only=True))
        if not rows:
            return []
        header = [str(c).strip() if c is not None else "" for c in rows[0]]
        return [dict(zip(header, r)) for r in rows[1:]]
    if suffix == ".xls":
        try:
            import xlrd
        except ImportError:
            raise ValidationError("读 .xls 需要 xlrd：pip install xlrd，或另存为 CSV/xlsx")
        book = xlrd.open_workbook(str(p))
        sheet = book.sheet_by_index(0)
        if sheet.nrows == 0:
            return []
        header = [str(c).strip() for c in sheet.row_values(0)]
        return [dict(zip(header, sheet.row_values(i))) for i in range(1, sheet.nrows)]
    raise ValidationError(f"不支持的点表格式 {suffix}（支持 .csv/.xlsx/.xls）")


def import_tags(path=None, text=None, rows=None):
    """导入地址标签，返回 {tags, count, duplicates, warnings}。"""
    raw = rows if rows is not None else _read_rows(path=path, text=text)
    tags, seen, duplicates, warnings = [], {}, [], []
    for i, row in enumerate(raw, start=2):
        name = _pick(row, _NAME_KEYS)
        if not name:
            continue
        if name in seen:
            duplicates.append(name)
            warnings.append(f"第 {i} 行标签重名 {name!r}（首次在第 {seen[name]} 行），已跳过后一条")
            continue
        seen[name] = i
        address = _pick(row, _ADDR_KEYS)
        tag = {
            "name": name,
            "address": address,
            "device": _pick(row, _DEVICE_KEYS),
            "format": infer_format(name, _pick(row, _TYPE_KEYS) or None),
            "description": _pick(row, _DESC_KEYS),
        }
        if not address:
            warnings.append(f"标签 {name!r} 无地址")
        tags.append(tag)
    return {"tags": tags, "count": len(tags), "duplicates": duplicates, "warnings": warnings}


def import_alarms(path=None, text=None, rows=None):
    raw = rows if rows is not None else _read_rows(path=path, text=text)
    alarms = []
    for row in raw:
        name = _pick(row, _NAME_KEYS + ("报警", "报警名称"))
        if not name:
            continue
        alarms.append({
            "name": name,
            "address": _pick(row, _ADDR_KEYS),
            "category": _pick(row, ("category", "类别")) or "0",
            "message": _pick(row, ("message", "报警信息", "信息", "说明", "description")),
        })
    return {"alarms": alarms, "count": len(alarms)}


_BIT_ADDR = re.compile(r"^[A-Za-z]{1,3}\d+(\.\d+)?$")


def is_bit_tag(tag):
    """位标签判定：地址带 .位号，或格式/名称表明布尔量。"""
    addr = (tag.get("address") or "").strip()
    if re.search(r"\.\d+$", addr):
        return True
    fmt = (tag.get("format") or "").strip().lower()
    return fmt in ("bit", "bool", "boolean", "位")


def lookup_tag(tags, name):
    """精确查标签；查不到时给近名候选，防『带不带指示后缀』选错。"""
    names = [t["name"] for t in tags]
    for t in tags:
        if t["name"] == name:
            return {"found": True, "tag": t, "near": []}
    near = difflib.get_close_matches(name, names, n=5, cutoff=0.6)
    # 前缀/后缀包含关系也算近名（如 布带3 vs 布带3指示）
    for n in names:
        if (n.startswith(name) or name.startswith(n)) and n not in near:
            near.append(n)
    return {"found": False, "tag": None, "near": near[:5],
            "warning": f"标签 {name!r} 不存在" + (f"，近名候选: {near[:5]}，请确认不要选错" if near else "")}
