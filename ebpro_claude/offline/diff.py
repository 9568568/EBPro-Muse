"""差分实验工具：比较两个 .emtp 明文，定位变化字节区与字符串变化。

标定方法（docs/EMTP_FORMAT.md 第 4 节）：EBPro 里每次只改一个属性，
保存前后各一份工程，解密 diff 明文——变化区即该属性的字段位置/编码。
"""
from .carchive import scan_cstringw
from .container import unpack


def diff_plaintext(a, b, context=16, max_regions=50):
    """返回变化区列表 [{offset_a, offset_b, len_a, len_b, hex_a, hex_b}]。
    用公共前缀/后缀逐段剥离，适合单字段变长替换的差分。"""
    regions = []
    ia = ib = 0
    while ia < len(a) and ib < len(b) and len(regions) < max_regions:
        # 跳过相同段
        while ia < len(a) and ib < len(b) and a[ia] == b[ib]:
            ia += 1
            ib += 1
        if ia >= len(a) and ib >= len(b):
            break
        # 找重新同步点：在窗口内找最长公共子串锚点（32 字节）
        start_a, start_b = ia, ib
        anchor = 32
        found = None
        for da in range(0, 4096):
            for db in range(0, 4096):
                if (a[start_a + da:start_a + da + anchor]
                        == b[start_b + db:start_b + db + anchor]
                        and len(a[start_a + da:start_a + da + anchor]) == anchor):
                    found = (da, db)
                    break
            if found:
                break
        if found is None:
            regions.append({"offset_a": start_a, "offset_b": start_b,
                            "len_a": len(a) - start_a, "len_b": len(b) - start_b,
                            "hex_a": a[start_a:start_a + 64].hex(" "),
                            "hex_b": b[start_b:start_b + 64].hex(" "),
                            "note": "未找到同步锚点，剩余全部视为变化区"})
            break
        da, db = found
        regions.append({
            "offset_a": start_a, "offset_b": start_b,
            "len_a": da, "len_b": db,
            "hex_a": a[start_a:start_a + min(da, 96)].hex(" "),
            "hex_b": b[start_b:start_b + min(db, 96)].hex(" "),
            "context_before": a[max(0, start_a - context):start_a].hex(" "),
        })
        ia, ib = start_a + da, start_b + db
    return regions


def diff_emtp(data_a, data_b):
    info_a, plain_a = unpack(data_a)
    info_b, plain_b = unpack(data_b)
    texts_a = [s["text"] for s in scan_cstringw(plain_a)]
    texts_b = [s["text"] for s in scan_cstringw(plain_b)]
    from collections import Counter
    ca, cb = Counter(texts_a), Counter(texts_b)
    removed = sorted((ca - cb).elements())
    added = sorted((cb - ca).elements())
    regions = diff_plaintext(plain_a, plain_b)
    return {
        "container_a": info_a.to_dict(), "container_b": info_b.to_dict(),
        "plaintext_size_a": len(plain_a), "plaintext_size_b": len(plain_b),
        "changed_regions": regions,
        "strings_removed": removed[:100], "strings_added": added[:100],
        "summary": f"变化区 {len(regions)} 处，字符串 -{len(removed)}/+{len(added)}",
    }
