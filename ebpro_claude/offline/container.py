""".emtp/.cmtp 容器层（反编译结论见 docs/EMTP_FORMAT.md）。

容器结构（2026-12-25 两样本实测：421s 58T 工程 + 497s MT8106 工程）:
    <u32 format>            文件格式码（两样本均为 492）
    FF FE FF                CStringW 魔数
    <u8 ver_len>            版本字符串字符数
    <UTF-16LE version>      如 "6.10.02.497"
    <u32 format2>           次格式码 = archive 版本（421s->493, 497s->495，
                            与剪贴板头版本号一致）
    <u32 blob_len>          加密块长度（format >= 0xEC 时存在）
    <blob>                  AES-128-ECB 密文，16 字节对齐

明文打包前填充：追加 0x54('T') 再补 0x00 到 16 字节对齐。
明文是 MFC CArchive 序列化流（见 carchive.py）。
"""
import hashlib
import struct
from dataclasses import dataclass

from ..errors import LosslessGateFailed, ValidationError
from .aes_ecb import aes128_ecb_decrypt, aes128_ecb_encrypt

# 容器固定密钥（公开实现 langsisi/ebpro_hmi_mcp 已复现，本项目两样本实测验证）
AES_KEY = b"F9FC048E41F94047"
MAGIC = b"\xff\xfe\xff"
TAIL_MARKER = 0x54
ENCRYPTED_MIN_FORMAT = 0xEC


@dataclass
class ContainerInfo:
    format: int
    format2: int
    version: str
    header_len: int
    blob_len: int
    encrypted: bool

    @property
    def archive_version(self):
        # EBPro 版本归一化（公开实现记录的规则）
        if 60 <= self.format <= 64:
            return 43
        if self.format == 316 and self.format2 == 334:
            return 335
        return self.format

    def raw_header(self):
        ver = self.version.encode("utf-16-le")
        head = (struct.pack("<I", self.format) + MAGIC
                + bytes([len(ver) // 2]) + ver
                + struct.pack("<I", self.format2))
        if self.encrypted:
            head += struct.pack("<I", self.blob_len)
        return head

    def to_dict(self):
        return {"format": self.format, "format2": self.format2,
                "version": self.version, "header_len": self.header_len,
                "blob_len": self.blob_len, "encrypted": self.encrypted,
                "archive_version": self.archive_version}


def parse_header(data):
    if len(data) < 12:
        raise ValidationError(f"容器过短: {len(data)} 字节")
    fmt = struct.unpack_from("<I", data, 0)[0]
    if data[4:7] != MAGIC:
        raise ValidationError(f"魔数错误 {data[4:8].hex()}（期望 fffeff<len>），不是 .emtp/.cmtp 容器")
    ver_chars = data[7]
    ver_end = 8 + 2 * ver_chars
    if ver_end + 4 > len(data):
        raise ValidationError("版本字符串被截断")
    version = data[8:ver_end].decode("utf-16-le")
    fmt2 = struct.unpack_from("<I", data, ver_end)[0]
    if fmt < ENCRYPTED_MIN_FORMAT:
        header_len = ver_end + 4
        return ContainerInfo(fmt, fmt2, version, header_len,
                             len(data) - header_len, False)
    if ver_end + 8 > len(data):
        raise ValidationError("blob_len 被截断")
    blob_len = struct.unpack_from("<I", data, ver_end + 4)[0]
    header_len = ver_end + 8
    if header_len + blob_len > len(data):
        raise ValidationError(
            f"blob_len={blob_len} 超出文件实际长度 {len(data) - header_len}")
    return ContainerInfo(fmt, fmt2, version, header_len, blob_len, True)


def unpack(data):
    """容器 -> (ContainerInfo, 明文 CArchive 流)。"""
    info = parse_header(data)
    blob = data[info.header_len:info.header_len + info.blob_len]
    if not info.encrypted:
        return info, blob
    if len(blob) % 16:
        raise ValidationError(f"密文长度 {len(blob)} 不是 16 字节整数倍")
    plain = aes128_ecb_decrypt(blob, AES_KEY)
    # 去填充：尾部 0x00* + 一个 0x54 标记
    stripped = plain.rstrip(b"\x00")
    if stripped.endswith(bytes([TAIL_MARKER])):
        plain = stripped[:-1]
    return info, plain


def pack(info, plain):
    """明文 -> 容器字节。填充规则与 EBPro 一致，保证往返逐字节一致。"""
    if not info.encrypted:
        return info.raw_header() + plain
    padded = plain + bytes([TAIL_MARKER])
    padded += b"\x00" * (-len(padded) % 16)
    blob = aes128_ecb_encrypt(padded, AES_KEY)
    new_info = ContainerInfo(info.format, info.format2, info.version,
                             info.header_len, len(blob), True)
    return new_info.raw_header() + blob


def verify_roundtrip(data):
    """无损往返门禁（容器级）：解包->打包必须与原文件逐字节一致。"""
    info, plain = unpack(data)
    rebuilt = pack(info, plain)
    ok = rebuilt == data
    result = {"ok": ok, "container": info.to_dict(),
              "file_size": len(data), "plaintext_size": len(plain),
              "sha256": hashlib.sha256(data).hexdigest()}
    if not ok:
        # 定位首个差异字节，方便诊断
        for i, (a, b) in enumerate(zip(rebuilt, data)):
            if a != b:
                result["first_diff_offset"] = i
                break
        result["rebuilt_size"] = len(rebuilt)
    return result


def require_lossless(data):
    result = verify_roundtrip(data)
    if not result["ok"]:
        raise LosslessGateFailed(
            "容器无损往返失败，拒绝编辑（门禁 1）", result)
    return result
