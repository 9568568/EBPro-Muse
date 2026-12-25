"""MFC CArchive 明文流的只读扫描（.emtp 解密后）。

已确认的编码（公开实现 + 本项目样本实测）:
- CStringW: FF FE FF + <u8 字符数> + UTF-16LE（控件描述/窗口标题等）
- std::wstring: <u16 UTF-8 字节数> + UTF-8
- 对象索引表: 0xFFFF = 新类（后跟 schema + 类名），0x8000|idx = 类引用
- 控件类型码: 数值输入 0x1D、数值显示 0x1E，公共控件 0x15-0x43，
  wtk 复合控件 0x44-0x75（无长度前缀，整块保留）
- 明文内嵌图片资源（PNG/BMP/JPEG 原样存放，样本实测见 PNG tEXt/IDAT）

本模块先做锚点扫描：找出全部 CStringW 字符串（描述/标题/标签候选）
与内嵌资源签名，为字段级解析与改写提供定位。未知结构原样保留。
"""
import re
import struct

OBJECT_TYPE_NAMES = {
    0x15: "text/文字", 0x1D: "numeric_input/数值输入",
    0x1E: "numeric_display/数值显示",
}
RESOURCE_SIGNATURES = {
    b"\x89PNG\r\n\x1a\n": "PNG",
    b"\xff\xd8\xff": "JPEG",
    b"BM": "BMP",
    b"GIF8": "GIF",
}


def read_cstringw(data, offset):
    """在 offset 处读 CStringW，返回 (字符串, 下一偏移) 或 None。"""
    if data[offset:offset + 3] != b"\xff\xfe\xff" or offset + 4 > len(data):
        return None
    n = data[offset + 3]
    end = offset + 4 + 2 * n
    if end > len(data):
        return None
    try:
        s = data[offset + 4:end].decode("utf-16-le")
    except UnicodeDecodeError:
        return None
    # 过滤误报：控制字符过多则不是真字符串
    if s and sum(1 for ch in s if ord(ch) < 0x20) > 0:
        return None
    return s, end


def encode_cstringw(s):
    if len(s) > 255:
        from ..errors import ValidationError
        raise ValidationError(f"CStringW 单字节长度上限 255 字符，得到 {len(s)}")
    return b"\xff\xfe\xff" + bytes([len(s)]) + s.encode("utf-16-le")


def read_wstring(data, offset):
    """std::wstring: <u16 UTF-8 字节数> + UTF-8。"""
    if offset + 2 > len(data):
        return None
    n = struct.unpack_from("<H", data, offset)[0]
    end = offset + 2 + n
    if n == 0 or end > len(data):
        return None
    try:
        return data[offset + 2:end].decode("utf-8"), end
    except UnicodeDecodeError:
        return None


def scan_cstringw(data, min_len=1):
    """扫描全部 CStringW 锚点，返回 [{offset, text, prev_byte}]。
    prev_byte 常为控件类型码（描述紧跟类型字节）。"""
    out = []
    idx = 0
    while True:
        idx = data.find(b"\xff\xfe\xff", idx)
        if idx < 0:
            break
        got = read_cstringw(data, idx)
        if got and len(got[0]) >= min_len:
            out.append({"offset": idx, "text": got[0],
                        "prev_byte": data[idx - 1] if idx > 0 else None})
            idx = got[1]
        else:
            idx += 3
    return out


def scan_resources(data):
    out = []
    for sig, name in RESOURCE_SIGNATURES.items():
        start = 0
        while True:
            idx = data.find(sig, start)
            if idx < 0:
                break
            if name == "BMP":  # 'BM' 误报多，要求文件头尺寸字段合理
                if idx + 6 <= len(data):
                    size = struct.unpack_from("<I", data, idx + 2)[0]
                    if 54 <= size <= len(data) - idx:
                        out.append({"offset": idx, "type": name, "size": size})
            else:
                out.append({"offset": idx, "type": name})
            start = idx + len(sig)
    return sorted(out, key=lambda r: r["offset"])


def scan_ascii_strings(data, min_len=6):
    return [{"offset": m.start(), "text": m.group().decode()}
            for m in re.finditer(rb"[\x20-\x7e]{%d,}" % min_len, data)]


def inspect_plaintext(data, sample=50):
    strings = scan_cstringw(data)
    resources = scan_resources(data)
    type_counts = {}
    for s in strings:
        pb = s["prev_byte"]
        if pb is not None and 0x15 <= pb <= 0x75:
            type_counts[pb] = type_counts.get(pb, 0) + 1
    return {
        "plaintext_size": len(data),
        "head_hex": data[:32].hex(" "),
        "cstringw_count": len(strings),
        "cstringw_sample": [s["text"] for s in strings[:sample]],
        "object_type_candidates": {
            f"0x{k:02X}" + (f" {OBJECT_TYPE_NAMES[k]}" if k in OBJECT_TYPE_NAMES else ""): v
            for k, v in sorted(type_counts.items())},
        "resources": resources[:100],
        "resource_counts": {t: sum(1 for r in resources if r["type"] == t)
                            for t in {r["type"] for r in resources}},
    }
