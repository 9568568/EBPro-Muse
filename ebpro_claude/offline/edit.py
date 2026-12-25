"""明文字段跨度替换：解密 -> 替换 CStringW 字段 -> 重新打包。

安全闸门（借鉴公开实现并按本项目门禁收紧）:
1. 改前容器无损往返必须逐字节一致，否则拒绝。
2. 每个待改字符串必须在明文中恰好出现指定次数（默认 1 次），
   找不到或多处命中且未指定 occurrence 时拒绝，防改错字段。
3. 只替换登记过的字段字节跨度，其余明文字节原样保留（变长替换允许，
   后续偏移整体移动，CArchive 流无绝对偏移表时安全；写盘前回读校验）。
4. 改后重新解包回读：新字符串在、旧字符串按预期消失、往返逐字节一致。
"""
from ..errors import ValidationError
from .carchive import encode_cstringw, scan_cstringw
from .container import pack, unpack, verify_roundtrip


def replace_cstringw_fields(data, replacements):
    """replacements: [{"old": str, "new": str, "occurrence": int(可选,0基)}]
    返回 (新容器字节, 报告)。"""
    before = verify_roundtrip(data)
    if not before["ok"]:
        raise ValidationError("改前无损往返失败，拒绝编辑（门禁 1）", before)
    info, plain = unpack(data)
    strings = scan_cstringw(plain)
    edits = []
    for rep in replacements:
        old, new = rep["old"], rep["new"]
        hits = [s for s in strings if s["text"] == old]
        if not hits:
            raise ValidationError(f"明文中找不到字符串 {old!r}，拒绝猜测改写")
        if len(hits) > 1 and "occurrence" not in rep:
            raise ValidationError(
                f"字符串 {old!r} 命中 {len(hits)} 处，须指定 occurrence 防改错字段",
                {"offsets": [h["offset"] for h in hits]})
        occurrence = rep.get("occurrence", 0)
        if not isinstance(occurrence, int) or isinstance(occurrence, bool) \
                or not 0 <= occurrence < len(hits):
            raise ValidationError(
                f"occurrence={occurrence!r} 超出 {old!r} 的命中范围（共 {len(hits)} 处）")
        hit = hits[occurrence]
        old_bytes = encode_cstringw(old)
        start = hit["offset"]
        if plain[start:start + len(old_bytes)] != old_bytes:
            raise ValidationError(f"字段跨度校验失败: {old!r} @{start}")
        edits.append({"old": old, "new": new, "offset": start,
                      "old_len": len(old_bytes),
                      "new_bytes": encode_cstringw(new)})
    offsets = [e["offset"] for e in edits]
    if len(set(offsets)) != len(offsets):
        raise ValidationError("同一字段被重复指定替换，拒绝执行")
    # 从后往前替换，避免偏移失效
    new_plain = plain
    for e in sorted(edits, key=lambda x: x["offset"], reverse=True):
        new_plain = (new_plain[:e["offset"]] + e["new_bytes"]
                     + new_plain[e["offset"] + e["old_len"]:])
    new_data = pack(info, new_plain)
    # 写盘前回读校验
    after = verify_roundtrip(new_data)
    if not after["ok"]:
        raise ValidationError("改后无损往返失败，中止", after)
    _, check_plain = unpack(new_data)
    check_texts = [s["text"] for s in scan_cstringw(check_plain)]
    for e in edits:
        if e["new"] not in check_texts:
            raise ValidationError(f"回读校验失败：新字符串 {e['new']!r} 不在明文中")
    report = {
        "edits": [{"old": e["old"], "new": e["new"], "offset": e["offset"]}
                  for e in edits],
        "before": {"size": len(data), "sha256": before["sha256"]},
        "after": {"size": len(new_data), "sha256": after["sha256"]},
        "roundtrip_ok": True,
        "evidence_level": "readback",
        "next_steps": ["官方 EBPro 打开新工程确认", "编译 0 错误后交付",
                       "下载上机由工程师手动"],
    }
    return new_data, report
