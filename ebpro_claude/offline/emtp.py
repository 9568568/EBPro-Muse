"""离线 .emtp 处理（主路线）与八道门禁的离线部分。

.emtp 内部格式未公开，本模块的诚实边界：
- 已验证模板工程克隆生成：plan/apply + 哈希绑定 + 隔离副本，输出新文件不覆盖源工程。
- 无损往返门禁：解析后序列化须与源字节一致才允许编辑；未知结构原样保留，
  不开放语义编辑，证明不了就拒绝——不猜测生成内部格式。
- 语义级离线写（改元件/地址）须等对应机型/版本/控件抓包验证后按 profile 开放；
  在此之前生成走「模板克隆 + 规格清单 + 在线粘贴微调」组合，交付报告标注证据等级。
"""
import hashlib
import json
import shutil
import time
from pathlib import Path

from ..errors import (ConfirmationRequired, LosslessGateFailed,
                      PlanHashMismatch, ValidationError)

EVIDENCE_LEVELS = ["readback", "compile", "simulate", "field"]
EVIDENCE_LABELS = {"readback": "读回", "compile": "官方编译",
                   "simulate": "离线模拟", "field": "实机"}


def sha256_file(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def analyze_project(path):
    p = Path(path)
    if not p.exists():
        raise ValidationError(f"工程文件不存在: {path}")
    data = p.read_bytes()
    return {
        "path": str(p), "name": p.name, "size": len(data),
        "sha256": hashlib.sha256(data).hexdigest(),
        "suffix": p.suffix.lower(),
        "head_hex": data[:16].hex(),
        "note": "内部结构语义解析按 profile 分级开放；未知字段原样保留",
    }


def lossless_roundtrip(path):
    """门禁 1：.emtp/.cmtp 走真容器往返（AES 解包->打包逐字节比对，
    见 docs/EMTP_FORMAT.md）；其它文件退回容器级恒等并明说。"""
    p = Path(path)
    if not p.exists():
        raise ValidationError(f"工程文件不存在: {path}")
    data = p.read_bytes()
    if p.suffix.lower() in (".emtp", ".cmtp"):
        from .container import verify_roundtrip
        result = verify_roundtrip(data)
        if not result["ok"]:
            raise LosslessGateFailed("容器无损往返门禁失败，拒绝编辑",
                                     {"path": str(p), **result})
        return {"ok": True, "path": str(p), "size": len(data),
                "sha256": result["sha256"], "parser_level": "emtp-container",
                "container": result["container"],
                "plaintext_size": result["plaintext_size"],
                "note": "AES-128-ECB 解包->打包逐字节一致；语义编辑按 profile 分级开放"}
    return {"ok": True, "path": str(p), "size": len(data),
            "sha256": hashlib.sha256(data).hexdigest(),
            "parser_level": "container",
            "note": "非 .emtp/.cmtp，容器级恒等；语义编辑须 profile 验证后开放"}


def make_plan(spec, template_path, output_path, operation="clone_generate"):
    """门禁 3：批量写先 plan。计划绑定源文件哈希，apply 时校验。"""
    info = analyze_project(template_path)
    lossless_roundtrip(template_path)
    plan = {
        "operation": operation,
        "created_at": time.strftime("%Y-%m-%dT%H:%M:%S%z"),
        "profile": spec.get("profile"),
        "template": {"path": info["path"], "sha256": info["sha256"], "size": info["size"]},
        "output": str(output_path),
        "windows": [{"id": w["id"], "title": w.get("title"),
                     "objects": len(w.get("objects", [])),
                     "tags": [o["tag"] for o in w.get("objects", []) if o.get("tag")]}
                    for w in spec.get("windows", [])],
        "spec_sha256": hashlib.sha256(
            json.dumps(spec, ensure_ascii=False, sort_keys=True).encode("utf-8")).hexdigest(),
    }
    return plan


def apply_plan(plan, spec, overwrite=False):
    """门禁 3+4：校验哈希、隔离副本输出新文件、不覆盖源工程。"""
    template = Path(plan["template"]["path"])
    output = Path(plan["output"])
    if template.resolve() == output.resolve():
        raise ValidationError("输出不能与源工程相同（隔离副本门禁：不覆盖源工程）")
    current = sha256_file(template)
    if current != plan["template"]["sha256"]:
        raise PlanHashMismatch("源工程已变更，计划失效，拒绝执行（请重新 plan）",
                               {"planned": plan["template"]["sha256"], "current": current})
    spec_hash = hashlib.sha256(
        json.dumps(spec, ensure_ascii=False, sort_keys=True).encode("utf-8")).hexdigest()
    if spec_hash != plan["spec_sha256"]:
        raise PlanHashMismatch("规格已变更，计划失效，拒绝执行（请重新 plan）",
                               {"planned": plan["spec_sha256"], "current": spec_hash})
    if output.exists() and not overwrite:
        raise ConfirmationRequired(f"输出文件已存在: {output}，覆盖须显式确认 overwrite=true")
    output.parent.mkdir(parents=True, exist_ok=True)
    backup = None
    if output.exists():  # 批量操作前自动备份
        backup = output.with_suffix(output.suffix + f".bak-{int(time.time())}")
        shutil.copy2(output, backup)
    shutil.copy2(template, output)
    # 规格清单随工程输出，供在线粘贴微调与读回比对（规格唯一源）
    manifest = output.with_suffix(output.suffix + ".spec.json")
    manifest.write_text(json.dumps(spec, ensure_ascii=False, indent=2), encoding="utf-8")
    return {"ok": True, "output": str(output), "spec_manifest": str(manifest),
            "output_sha256": sha256_file(output),
            "backup": str(backup) if backup else None,
            "evidence_level": "readback",
            "next_steps": ["官方 EBPro 打开编译（eb_compile）",
                           "离线模拟逐页截图（eb_simulate）",
                           "需要时在线逐窗粘贴微调（eb_paste_objects）",
                           "工程师核对后手动下载上机、现场验证"]}


def create_workspace(base_dir, name):
    """隔离工作区：编辑在副本上进行（门禁 4）。"""
    if not name or Path(name).name != name or name in (".", ".."):
        raise ValidationError(f"工作区名不能含路径分隔符: {name!r}")
    ws = Path(base_dir) / name
    ws.mkdir(parents=True, exist_ok=True)
    for sub in ("project", "spec", "iotable", "reports", "screenshots"):
        (ws / sub).mkdir(exist_ok=True)
    return {"workspace": str(ws),
            "dirs": ["project", "spec", "iotable", "reports", "screenshots"]}


def deliver_package(output_dir, files, evidence_level="readback", report=None):
    """交付包：工程+规格+点表+校验报告+SHA256 清单，标注证据等级（门禁 6）。"""
    if evidence_level not in EVIDENCE_LEVELS:
        raise ValidationError(f"证据等级必须是 {EVIDENCE_LEVELS} 之一")
    out = Path(output_dir)
    out.mkdir(parents=True, exist_ok=True)
    names = [Path(f).name for f in files]
    if len(set(names)) != len(names):
        raise ValidationError(f"交付文件重名（同名文件会互相覆盖）: {names}")
    manifest = []
    for f in files:
        src = Path(f)
        if not src.exists():
            raise ValidationError(f"交付文件不存在: {f}")
        dst = out / src.name
        if src.resolve() != dst.resolve():
            shutil.copy2(src, dst)
        manifest.append({"file": src.name, "size": dst.stat().st_size,
                         "sha256": sha256_file(dst)})
    delivery = {
        "delivered_at": time.strftime("%Y-%m-%dT%H:%M:%S%z"),
        "evidence_level": evidence_level,
        "evidence_label": EVIDENCE_LABELS[evidence_level],
        "evidence_note": "编译通过不等于现场验收；未达等级已明说" if evidence_level != "field"
                         else "已实机验证",
        "files": manifest,
        "report": report or {},
    }
    (out / "DELIVERY.json").write_text(
        json.dumps(delivery, ensure_ascii=False, indent=2), encoding="utf-8")
    lines = [f"{m['sha256']}  {m['file']}" for m in manifest]
    (out / "SHA256SUMS.txt").write_text("\n".join(lines) + "\n", encoding="utf-8")
    return {"ok": True, "output_dir": str(out), **delivery}
