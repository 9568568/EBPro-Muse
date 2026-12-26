"""配置：JSON 文件，不写死。查找顺序：$EBPRO_CLAUDE_CONFIG > ./ebpro-claude.json > 默认。"""
import json
import os
from pathlib import Path

DEFAULTS = {
    "profile": "ebpro-497s-mt8106ip",
    "engine_path": None,          # None 时自动找 engine/WeintekMcp.exe
    "engine_timeout": 60,
    "workspace_dir": "workspace",
}


def load_config(path=None):
    cfg = dict(DEFAULTS)
    candidates = [path, os.environ.get("EBPRO_CLAUDE_CONFIG"), "ebpro-claude.json"]
    for c in candidates:
        if c and Path(c).exists():
            cfg.update(json.loads(Path(c).read_text(encoding="utf-8")))
            cfg["_config_path"] = str(c)
            break
    if not cfg.get("engine_path"):
        for cand in (Path("engine/WeintekMcp.exe"),
                     Path(__file__).resolve().parent.parent / "engine" / "WeintekMcp.exe"):
            if cand.exists():
                cfg["engine_path"] = str(cand)
                break
    return cfg
