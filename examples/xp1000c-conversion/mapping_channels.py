"""Map XP1000C device channels to data variables.

The channel->variable binding is an int32 index array inside the
WndDevice object blob, right after the last device variable name;
-1 means the channel is defined but unconnected. The anchor name
depends on the project, so pass it explicitly.

Usage: python mapping_channels.py <input.MCE> <work_dir> --anchor <last_var_name>
Reads <work_dir>/extracted.json (from extract_mce.py), writes
channel_map.json / channel_map.csv into <work_dir>.
"""
import argparse
import csv
import json
import pathlib
import struct

from extract_mce import fix_text, repair_header


def map_channels(src: pathlib.Path, channels, anchor: str, data_rows):
    from access_parser import AccessParser

    db = AccessParser(str(repair_header(src)))
    blob = bytes(db.parse_table("WndDevice")["lbObjects"][0])
    needle = anchor.encode("gbk")
    pos = blob.find(needle)
    if pos < 0:
        raise ValueError(f"anchor {anchor!r} not found in WndDevice blob")
    start = pos + len(needle) + 2
    vals = [struct.unpack_from("<i", blob, start + 4 * k)[0]
            for k in range(len(channels))]
    rows = []
    for ch, v in zip(channels, vals):
        var = data_rows[v]["name"] if 0 <= v < len(data_rows) else None
        rows.append({"channel": ch, "data_row": v, "var": var})
    return rows


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("input", type=pathlib.Path)
    ap.add_argument("work_dir", type=pathlib.Path)
    ap.add_argument("--anchor", required=True,
                    help="last device variable name before the index array")
    args = ap.parse_args()

    from access_parser import AccessParser

    ext = json.loads((args.work_dir / "extracted.json").read_text("utf-8"))
    db = AccessParser(str(repair_header(args.input)))
    t = db.parse_table("Data")
    data_rows = [{"row": i, "id": t["iDataID"][i],
                  "name": fix_text(t["strName"][i])}
                 for i in range(len(t["strName"]))]

    rows = map_channels(args.input, ext["channels"], args.anchor, data_rows)
    (args.work_dir / "channel_map.json").write_text(
        json.dumps(rows, ensure_ascii=False, indent=1), encoding="utf-8")
    with open(args.work_dir / "channel_map.csv", "w", newline="",
              encoding="utf-8") as f:
        w = csv.DictWriter(f, fieldnames=["channel", "data_row", "var"])
        w.writeheader()
        w.writerows(rows)
    connected = [r for r in rows if r["var"]]
    print("channels", len(rows), "connected", len(connected),
          "unconnected", len(rows) - len(connected))


if __name__ == "__main__":
    main()
