"""Optional: generate an MT8106iE .emtp from spec/tags/alarms via emtp-toolkit.

emtp-toolkit (taozhejun/ebpro-hmi-toolkit, MIT, wheel-only) has no LS
driver and no MT8103iE/MT8106iP in its model table, and fails
roundtrip on EBPro 6.09 projects. This script uses its Python SDK to
inject the LS driver into a *new* MT8106iE project instead of editing
an existing template. LS calibration from a real template's address
slots: driver_id=92, PW_Bit reg_code=1, MW_Bit reg_code=2, D reg_code=9;
bit addresses are emitted dotted-hex (e.g. '0.A'); EBPro acceptance of
that form is unverified -- open/compile/simulate in EBPro before use,
never download straight to a panel.

Install the toolkit only in an isolated venv and NEVER run its
install-ai command (it writes into AI skill directories).

Usage: python build_with_toolkit_ls.py <work_dir> <out.emtp> [--small]
"""
import argparse
import csv
import json
import pathlib

from emtp_toolkit import address as addr_mod
from emtp_toolkit.address import Address, RegisterSpec, register_device_driver_hint
from emtp_toolkit.builder import ProjectBuilder
from emtp_toolkit.subsystems import CPortObject

LS = "LS XBM/XBC/XGK CPU DIRECT"
addr_mod.DRIVER_FAMILY_TABLES["LS"] = {
    "PW_Bit": RegisterSpec(1, "PW_Bit", is_bit=True, is_word_bit=True, radix="H"),
    "MW_Bit": RegisterSpec(2, "MW_Bit", is_bit=True, is_word_bit=True, radix="H"),
    "D": RegisterSpec(9, "D", is_bit=False),
    "P": RegisterSpec(1, "PW_Bit", is_bit=True, is_word_bit=True, radix="H"),
    "M": RegisterSpec(2, "MW_Bit", is_bit=True, is_word_bit=True, radix="H"),
}
addr_mod._DRIVER_ID_TO_FAMILY[92] = "LS"
register_device_driver_hint(LS, "LS")

FMT = {"16-bit Unsigned": 6, "32-bit Unsigned": 8, "32-bit Float": 10}


def ls_addr(a: str) -> Address:
    """P0000.A / M0004.B / D0100 -> toolkit Address with LS calibration."""
    head = a[0]
    if head == "D":
        return Address(device=LS, reg_type="D", address=int(a[1:]),
                       driver_hint="LS")
    word, bit = a[1:].split(".")
    reg = "PW_Bit" if head == "P" else "MW_Bit"
    return Address(device=LS, reg_type=reg,
                   address=f"{int(word)}.{bit.upper()}", driver_hint="LS")


def make_port() -> CPortObject:
    p = CPortObject(device_name=LS, driver_id=92)
    p.port_or_mode_56 = 8000
    p.station_no = 1
    p.interface_type = 0        # serial
    p.com_port_no = 1           # COM1
    p.serial_mode = 1           # RS-232 (assumed, unverified)
    p.baud_rate_code = 4        # 115200
    p.data_bits = 8
    p.stop_bits = 1
    p.parity = 0
    p.timeout_and_retry = 10 | (2 << 16)
    return p


def small(out: pathlib.Path):
    """One-window smoke test: verify LS slot encoding before full build."""
    pb = ProjectBuilder.new_blank(model="MT8106iE")
    pb.set_startup_window(10)
    pb.add_plc_port(make_port())
    wb = pb.window(10, "LS smoke test")
    wb.add_text("P0000.A", (24, 24, 324, 60), font_size=16)
    wb.add_bit_lamp(ls_addr("P0000.A"), (24, 80, 224, 120),
                    off_text="OFF", on_text="ON")
    wb.add_text("D0100", (24, 140, 224, 176), font_size=16)
    wb.add_numeric_display(ls_addr("D0100"), (24, 190, 224, 230),
                           data_format=6)
    wb.add_toggle_switch(ls_addr("M0001.0"), (24, 250, 224, 290),
                         off_text="OFF", on_text="ON")
    pb.save(out)
    print("saved", out, out.stat().st_size)


def full(work: pathlib.Path, out: pathlib.Path):
    spec = json.loads((work / "spec.json").read_text("utf-8"))
    pb = ProjectBuilder.new_blank(model="MT8106iE")
    pb.set_startup_window(10)
    pb.add_plc_port(make_port())
    ntags = 0
    with open(work / "tags.csv", newline="", encoding="utf-8") as f:
        for row in csv.DictReader(f):
            try:
                pb.add_tag(row["name"], ls_addr(row["address"]),
                           comment=row.get("description", ""))
                ntags += 1
            except Exception as e:
                print("tag skip", row, e)
    nalarms = 0
    with open(work / "alarms.csv", newline="", encoding="utf-8") as f:
        for row in csv.DictReader(f):
            pb.add_bit_alarm(ls_addr(row["address"]), row["message"])
            nalarms += 1
    counts = {}
    for w in spec["windows"]:
        wb = pb.window(int(w["id"]), w["title"])
        for o in w["objects"]:
            rect = (o["x"], o["y"], o["x"] + o["w"], o["y"] + o["h"])
            t = o["type"]
            counts[t] = counts.get(t, 0) + 1
            if t == "background":
                continue
            elif t == "text":
                wb.add_text(o["label"], rect,
                            font_size=16 if o["h"] >= 30 else 14)
            elif t == "bit_lamp":
                wb.add_bit_lamp(ls_addr(o["address"]), rect,
                                off_text="OFF", on_text="ON", font_size=12)
            elif t == "toggle_switch":
                wb.add_toggle_switch(ls_addr(o["address"]), rect,
                                     off_text=o.get("label", ""),
                                     on_text=o.get("label", ""),
                                     font_size=14)
            elif t == "numeric":
                wb.add_numeric_display(
                    ls_addr(o["address"]), rect,
                    data_format=FMT.get(o.get("format"), 6),
                    frac_digits=int(o.get("decimals", 0)),
                    int_digits=6, font_size=16)
            else:
                raise ValueError(t)
    pb.save(out)
    print("saved", out, out.stat().st_size,
          "tags", ntags, "alarms", nalarms, "counts", counts)


def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("work_dir", type=pathlib.Path)
    ap.add_argument("out", type=pathlib.Path)
    ap.add_argument("--small", action="store_true",
                    help="one-window smoke test instead of full build")
    args = ap.parse_args()
    if args.small:
        small(args.out)
    else:
        full(args.work_dir, args.out)


if __name__ == "__main__":
    main()
