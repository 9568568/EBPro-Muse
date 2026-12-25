"""Build an EBPro-Muse spec (tags/alarms/windows) from extracted XP1000C data.

Layout is a variable-driven grid re-layout at the target resolution,
not a pixel replica of the original screens (exact control geometry
is not decoded). Alarm messages default to the variable name; edit
alarms.csv afterwards for production wording.

Usage: python build_spec.py <work_dir> [--model MT8106iE] [--width 1024] [--height 600]
Reads extracted.json + channel_map.json, writes spec.json, tags.csv,
alarms.csv, coverage.json into <work_dir>.
"""
import argparse
import csv
import json
import pathlib
import re

LS_DEVICE = "LS XBM/XBC/XGK CPU DIRECT"
BUTTON_RE = re.compile(r"按钮|开关|清零|复位|启停|切换|开$|关$")


def channel_address(channel: str):
    """XP1000C channel name -> (EBPro address, numeric format or None).

    DWUB/DDUB/DDF are D-word variants (16U/32U/32F); bit channels keep
    their hex bit number, e.g. 读写P0000.A -> P0000.A.
    """
    m = re.match(r"(读写|只读)(.+)", channel)
    a = m.group(2) if m else channel
    if a.startswith("DWUB"):
        return "D" + a[4:], "16-bit Unsigned"
    if a.startswith("DDUB"):
        return "D" + a[4:], "32-bit Unsigned"
    if a.startswith("DDF"):
        return "D" + a[3:], "32-bit Float"
    return a, None


def build(work: pathlib.Path, model: str, width: int, height: int):
    ext = json.loads((work / "extracted.json").read_text("utf-8"))
    cmap = json.loads((work / "channel_map.json").read_text("utf-8"))
    connected = [r for r in cmap if r["var"]]

    with open(work / "tags.csv", "w", newline="", encoding="utf-8") as f:
        w = csv.writer(f)
        w.writerow(["name", "address", "device", "description"])
        for r in connected:
            addr, fmt = channel_address(r["channel"])
            w.writerow([r["var"], addr, LS_DEVICE,
                        r["channel"] + (f" {fmt}" if fmt else "")])

    var_addr = {r["var"]: channel_address(r["channel"])[0]
                for r in connected}
    with open(work / "alarms.csv", "w", newline="", encoding="utf-8") as f:
        w = csv.writer(f)
        w.writerow(["name", "address", "category", "message"])
        for a in ext["alarm"]:
            if a["data"] and a["data"] in var_addr:
                w.writerow([a["data"], var_addr[a["data"]], 0, a["data"]])

    windows, coverage = [], {}
    for wi, win in enumerate(ext["windows"]):
        texts = win["texts"]
        bound = [r for r in connected
                 if any(r["var"] == t or r["var"] in t for t in texts)]
        objs = [{"type": "background", "x": 0, "y": 0,
                 "w": width, "h": height, "background_state": 9},
                {"type": "text", "x": 24, "y": 12, "w": 600, "h": 36,
                 "label": win["name"]}]
        cols, cw, chh = 4, 240, 64
        for i, r in enumerate(bound[:32]):
            x, y = 24 + (i % cols) * cw, 64 + (i // cols) * chh
            addr, fmt = channel_address(r["channel"])
            objs.append({"type": "text", "x": x, "y": y, "w": 220,
                         "h": 24, "label": r["var"]})
            if fmt:
                objs.append({"type": "numeric", "x": x, "y": y + 26,
                             "w": 160, "h": 32, "tag": r["var"],
                             "address": addr, "format": fmt,
                             "decimals": 2 if "Float" in fmt else 0})
            elif BUTTON_RE.search(r["var"]):
                objs.append({"type": "toggle_switch", "x": x, "y": y + 26,
                             "w": 120, "h": 32, "tag": r["var"],
                             "address": addr, "label": r["var"]})
            else:
                objs.append({"type": "bit_lamp", "x": x, "y": y + 26,
                             "w": 48, "h": 32, "tag": r["var"],
                             "address": addr})
            coverage.setdefault(r["var"], []).append(win["name"])
        windows.append({"id": 10 + wi, "title": win["name"],
                        "background_state": 9, "objects": objs,
                        "_source_controls": win["control_count"],
                        "_bound_vars": len(bound)})

    spec = {"hmi": {"model": model, "width": width, "height": height},
            "devices": [{"name": LS_DEVICE, "com": "COM1", "baud": 115200}],
            "windows": windows}
    (work / "spec.json").write_text(
        json.dumps(spec, ensure_ascii=False, indent=1), encoding="utf-8")
    uncovered = [r["var"] for r in connected if r["var"] not in coverage]
    (work / "coverage.json").write_text(
        json.dumps({"covered": coverage, "uncovered": uncovered},
                   ensure_ascii=False, indent=1), encoding="utf-8")
    print("windows", [(w["title"], w["_bound_vars"], len(w["objects"]))
                      for w in windows])
    print("covered vars", len(coverage), "/", len(connected))


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("work_dir", type=pathlib.Path)
    ap.add_argument("--model", default="MT8106iE")
    ap.add_argument("--width", type=int, default=1024)
    ap.add_argument("--height", type=int, default=600)
    args = ap.parse_args()
    build(args.work_dir, args.model, args.width, args.height)


if __name__ == "__main__":
    main()
