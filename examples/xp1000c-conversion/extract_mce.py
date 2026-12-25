"""Extract windows/variables/channels/alarms from an LS XP1000C .MCE file.

The .MCE is an MCGS Jet (Access) database whose first 8 header bytes are
altered. We repair a *copy* of the header and parse tables with
access-parser (pip install access-parser). The original file is never
modified. Output: extracted.json next to the chosen output path.

Usage: python extract_mce.py <input.MCE> <output_dir>
"""
import argparse
import json
import pathlib
import re
import tempfile


def fix_text(s):
    """MCGS stores GBK text that access-parser surfaces as latin1."""
    if not isinstance(s, str):
        return s
    try:
        return s.encode("latin1").decode("gbk")
    except Exception:
        return s


def text_runs(blob):
    txt = bytes(blob).decode("gbk", errors="ignore")
    return [r.strip() for r in
            re.findall(r"[\u4e00-\u9fffA-Za-z0-9_./:：()（）\- ]{2,60}", txt)
            if r.strip()]


def repair_header(src: pathlib.Path) -> pathlib.Path:
    data = bytearray(src.read_bytes())
    data[0:4] = b"\x00\x01\x00\x00"
    data[4:8] = b"Stan"
    tmp = pathlib.Path(tempfile.mkstemp(suffix=".mdb")[1])
    tmp.write_bytes(data)
    return tmp


def extract(src: pathlib.Path) -> dict:
    from access_parser import AccessParser

    db = AccessParser(str(repair_header(src)))
    out = {}

    t = db.parse_table("Data")
    out["data"] = [
        {"id": t["iDataID"][i], "type": t["iDataType"][i],
         "name": fix_text(t["strName"][i]), "note": fix_text(t["strNote"][i])}
        for i in range(len(t["strName"]))
    ]

    t = db.parse_table("Alarm")
    did = {d["id"]: d["name"] for d in out["data"]}
    out["alarm"] = [
        {"data": did.get(t["iDataObjID"][i]),
         "note": fix_text(t["strNote"][i]), "priority": t["iPriority"][i]}
        for i in range(len(t["iAlarmID"]))
    ]

    # Device channels live as text runs in the WndDevice object blob;
    # the channel list repeats, so stop at the first repeat.
    blob = bytes(db.parse_table("WndDevice")["lbObjects"][0])
    runs = text_runs(blob)
    channels, seen = [], set()
    for r in runs:
        if re.match(r"^(读写|只读)[PMD]", r):
            if r in seen:
                break
            seen.add(r)
            channels.append(r)
    out["channels"] = channels
    # Variable names precede the 设备0 (device 0) marker.
    idx = runs.index("设备0")
    out["device_vars"] = [r for r in runs[:idx] if r not in
                          ("MCGS-SET DOCUMENT", "VERSION 01.00",
                           "CDevHalComm", "CDevDll")]

    t = db.parse_table("WndUser")
    windows = []
    for i in range(len(t["strName"])):
        blob = bytes(t["lbObjects"][i])
        txt = blob.decode("gbk", errors="ignore")
        controls = sorted(set(re.findall(r"控件\d+", txt)),
                          key=lambda s: int(s[2:]))
        # Readable window texts; bitmap noise in large windows is
        # filtered by requiring common HMI vocabulary characters.
        texts = []
        for r in text_runs(blob):
            if (re.search(r"[\u4e00-\u9fff]", r) and len(r) <= 40
                    and r not in texts
                    and re.search(r"[控件窗口画面故障记录统计功能返回启动停止"
                                  r"清零设定显示参数检测开关指示灯]", r)):
                texts.append(r)
        windows.append({"id": t["iID"][i], "name": fix_text(t["strName"][i]),
                        "blob_bytes": len(blob), "controls": controls,
                        "control_count": len(controls), "texts": texts})
    out["windows"] = windows
    return out


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("input", type=pathlib.Path)
    ap.add_argument("output_dir", type=pathlib.Path)
    args = ap.parse_args()
    out = extract(args.input)
    args.output_dir.mkdir(parents=True, exist_ok=True)
    (args.output_dir / "extracted.json").write_text(
        json.dumps(out, ensure_ascii=False, indent=1), encoding="utf-8")
    print("vars", len(out["device_vars"]), "channels", len(out["channels"]),
          "windows", len(out["windows"]), "alarms", len(out["alarm"]))


if __name__ == "__main__":
    main()
