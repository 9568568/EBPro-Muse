"""离线校验：越界/重叠/地址非法/背景状态号误引/绑定审计/几何读回比对。"""
import re

from ..iotable.importer import lookup_tag

# LS 位地址字.位十六进制位号（P0000.A / M0001.F）与普通字地址均合法
_ADDR_OK = re.compile(r"^[A-Za-z]{1,4}\d{1,6}(\.[0-9A-Fa-f]{1,2})?$|^\d{5,6}$")


def _issue(level, window, message, obj=None):
    return {"level": level, "window": window, "message": message,
            "object": (obj or {}).get("tag") or (obj or {}).get("label") or (obj or {}).get("type")}


def lint_spec(spec, profile=None):
    hmi = spec.get("hmi", {})
    width, height = hmi.get("width", 1024), hmi.get("height", 600)
    bg_states = (profile or {}).get("background_states", {})
    known_states = set(bg_states.values())
    issues = []
    for w in spec.get("windows", []):
        wid = w.get("id")
        # 背景图保护（门禁 7）：状态号须与档案一致，误引会串图
        state = w.get("background_state")
        title = w.get("title")
        if title in bg_states and bg_states[title] != state:
            issues.append(_issue("error", wid,
                f"背景状态号误引：{title} 应引用状态 {bg_states[title]}，规格写的是 {state}（会串成别的页背景）"))
        elif known_states and state is not None and state not in known_states:
            issues.append(_issue("warning", wid, f"背景状态 {state} 不在档案已知状态 {sorted(known_states)} 内"))
        rects = []
        for o in w.get("objects", []):
            if o["type"] == "background":
                continue
            if o["x"] < 0 or o["y"] < 0 or o["x"] + o["w"] > width or o["y"] + o["h"] > height:
                issues.append(_issue("error", wid,
                    f"越界：x={o['x']} y={o['y']} w={o['w']} h={o['h']} 超出 {width}x{height}", o))
            addr = (o.get("address") or "").strip()
            if o.get("tag") and addr and not _ADDR_OK.match(addr):
                issues.append(_issue("error", wid, f"地址非法：{addr!r}", o))
            if o.get("tag") and not addr:
                issues.append(_issue("warning", wid, f"元件绑了标签 {o['tag']!r} 但无地址", o))
            rects.append(o)
        for i in range(len(rects)):
            for j in range(i + 1, len(rects)):
                a, b = rects[i], rects[j]
                if (a["x"] < b["x"] + b["w"] and b["x"] < a["x"] + a["w"]
                        and a["y"] < b["y"] + b["h"] and b["y"] < a["y"] + a["h"]):
                    # 文字标签与同格数值上下排布不算重叠；真重叠才报
                    issues.append(_issue("warning", wid,
                        f"元件重叠：{a.get('tag') or a.get('label') or a['type']} 与 "
                        f"{b.get('tag') or b.get('label') or b['type']}", a))
    errors = [i for i in issues if i["level"] == "error"]
    return {"ok": not errors, "errors": len(errors),
            "warnings": len(issues) - len(errors), "issues": issues}


def binding_audit(spec, tags):
    """元件地址与标签表逐项核对：错绑/漏绑/近名。"""
    by_name = {t["name"]: t for t in tags}
    bound, problems = {}, []
    for w in spec.get("windows", []):
        for o in w.get("objects", []):
            name = o.get("tag")
            if not name:
                continue
            bound.setdefault(name, []).append(w.get("id"))
            tag = by_name.get(name)
            if tag is None:
                near = lookup_tag(tags, name)["near"]
                problems.append({"level": "error", "window": w.get("id"), "tag": name,
                                 "message": f"错绑：标签 {name!r} 不在点表中" +
                                            (f"，近名候选 {near}" if near else "")})
            elif o.get("address") and tag.get("address") and o["address"] != tag["address"]:
                problems.append({"level": "error", "window": w.get("id"), "tag": name,
                                 "message": f"地址不一致：规格 {o['address']} vs 点表 {tag['address']}"})
    unbound = [t["name"] for t in tags if t["name"] not in bound]
    return {"ok": not problems, "bound_tags": sorted(bound), "unbound_tags": unbound,
            "problems": problems,
            "summary": f"已绑 {len(bound)}/{len(tags)} 个标签，问题 {len(problems)} 个"}


def compare_geometry(spec_objects, readback_objects, tolerance=0):
    """粘后读回比对：规格几何 vs read_window 读回几何，偏差清单供数字修正。"""
    def key(o):
        return (o.get("type"), o.get("tag") or o.get("label") or "")
    readback = {key(o): o for o in readback_objects}
    deviations, missing = [], []
    for o in spec_objects:
        r = readback.get(key(o))
        if r is None:
            missing.append(key(o))
            continue
        diff = {k: {"spec": o[k], "readback": r.get(k)}
                for k in ("x", "y", "w", "h")
                if abs((r.get(k) or 0) - o[k]) > tolerance}
        if diff:
            deviations.append({"object": key(o), "diff": diff,
                               "fix": {k: o[k] for k in diff}})
    return {"ok": not deviations and not missing, "deviations": deviations,
            "missing": [list(m) for m in missing],
            "summary": f"偏差 {len(deviations)} 个，缺失 {len(missing)} 个"}
