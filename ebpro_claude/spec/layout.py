"""点表 -> 五页默认布局规格（运行总览/手动操作/参数设置/报警记录/IO监控）。

深色工业风默认：1024x600、顶部标题栏 56px、底部导航 64px、
内容区网格排布，几何全部绝对值（几何锁死）。
"""
from ..iotable.importer import is_bit_tag

PAGES = [
    (11, "运行总览", 9),
    (12, "手动操作", 6),
    (13, "参数设置", 5),
    (14, "报警记录", 1),
    (15, "IO监控", 2),
]
HEADER_H, NAV_H, MARGIN, GAP = 56, 64, 24, 16


def _nav_objects(width, height, current_id):
    objs, bw = [], (width - MARGIN * 2 - GAP * 4) // 5
    for i, (wid, title, _state) in enumerate(PAGES):
        objs.append({
            "type": "function_key", "x": MARGIN + i * (bw + GAP),
            "y": height - NAV_H + 8, "w": bw, "h": NAV_H - 16,
            "label": title, "action": f"goto_window:{wid}",
            "active": wid == current_id,
        })
    return objs


def _grid_objects(tags, width, height, kind):
    """内容区网格：每格 标签文字 + 数值/位灯，几何锁死不随文字变形。"""
    cols, cell_w, cell_h = 3, (width - MARGIN * 2 - GAP * 2) // 3, 72
    top = HEADER_H + MARGIN
    max_rows = max(1, (height - NAV_H - top - MARGIN) // (cell_h + GAP))
    objs = []
    for idx, tag in enumerate(tags[: cols * max_rows]):
        col, row = idx % cols, idx // cols
        x, y = MARGIN + col * (cell_w + GAP), top + row * (cell_h + GAP)
        objs.append({"type": "text", "x": x, "y": y, "w": cell_w, "h": 28,
                     "label": tag["name"]})
        if kind == "bit" or is_bit_tag(tag):
            objs.append({"type": "bit_lamp", "x": x, "y": y + 32, "w": 48, "h": 32,
                         "tag": tag["name"], "address": tag.get("address", "")})
            if kind == "manual":
                objs.append({"type": "toggle_switch", "x": x + 64, "y": y + 32,
                             "w": 96, "h": 32, "tag": tag["name"],
                             "address": tag.get("address", ""), "label": "启停"})
        else:
            objs.append({"type": "numeric", "x": x, "y": y + 32, "w": 160, "h": 36,
                         "tag": tag["name"], "address": tag.get("address", ""),
                         "format": tag.get("format") or "16-bit Unsigned",
                         "decimals": 2 if (tag.get("format") or "").endswith("Float") else 0})
    overflow = len(tags) - cols * max_rows
    return objs, max(0, overflow)


def build_five_page_spec(tags, alarms=None, profile="ebpro-497s-mt8106ip",
                         hmi_model="MT8106iP", width=1024, height=600,
                         device="LS XBM/XBC/XGK CPU DIRECT", com="COM1", baud=115200):
    bit_tags = [t for t in tags if is_bit_tag(t)]
    word_tags = [t for t in tags if not is_bit_tag(t)]
    plan = {
        11: (word_tags[:12] + bit_tags[:6], "mixed"),
        12: (bit_tags, "manual"),
        13: (word_tags, "word"),
        15: (tags, "mixed"),
    }
    windows, warnings = [], []
    for wid, title, bg_state in PAGES:
        objects = [
            {"type": "background", "x": 0, "y": 0, "w": width, "h": height,
             "background_state": bg_state},
            {"type": "text", "x": MARGIN, "y": 12, "w": 480, "h": 36, "label": title},
        ]
        if wid == 14:
            objects.append({"type": "alarm_display", "x": MARGIN, "y": HEADER_H + MARGIN,
                            "w": width - MARGIN * 2, "h": height - HEADER_H - NAV_H - MARGIN * 2,
                            "category_range": "0-255",
                            "alarm_count": len(alarms or [])})
        else:
            page_tags, kind = plan[wid]
            grid, overflow = _grid_objects(page_tags, width, height, kind)
            objects.extend(grid)
            if overflow:
                warnings.append(f"{title} 页有 {overflow} 个点超出单页容量，未排入（需分页或精简点表）")
        objects.extend(_nav_objects(width, height, wid))
        windows.append({"id": wid, "title": title, "background_state": bg_state,
                        "objects": objects})
    spec = {
        "profile": profile,
        "hmi": {"model": hmi_model, "width": width, "height": height},
        "devices": [{"name": device, "com": com, "baud": baud}],
        "windows": windows,
        "alarms": alarms or [],
        "style": {"theme": "dark-industrial", "header_h": HEADER_H, "nav_h": NAV_H},
    }
    return {"spec": spec, "warnings": warnings,
            "summary": {"windows": len(windows), "tags": len(tags),
                        "bit_tags": len(bit_tags), "word_tags": len(word_tags),
                        "alarms": len(alarms or [])}}
