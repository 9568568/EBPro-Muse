"""版本档案：EBPro 升级只新增档案 JSON，不改代码（门禁 2）。"""
import json
from pathlib import Path

from ..errors import ProfileMismatch

_DIR = Path(__file__).parent


def list_profiles():
    out = []
    for p in sorted(_DIR.glob("*.json")):
        try:
            out.append(json.loads(p.read_text(encoding="utf-8")))
        except (OSError, ValueError):
            continue
    return out


def load_profile(name):
    for prof in list_profiles():
        if prof.get("name") == name:
            return prof
    raise ProfileMismatch(
        f"未找到版本档案 {name!r}，拒绝猜测生成",
        {"available": [p["name"] for p in list_profiles()],
         "hint": "新 EBPro 版本/机型须先抓样本(capture)+校准(calibrate)，再新增档案"},
    )


def check_profile(profile, hmi_model=None, driver=None, object_types=None):
    """profile 限定门禁：不匹配直接拒绝并说明缺什么。"""
    problems = []
    if hmi_model and hmi_model not in profile.get("hmi_models", []):
        problems.append(f"机型 {hmi_model} 不在档案 {profile['name']} 支持清单 {profile.get('hmi_models')}")
    if driver and driver not in profile.get("drivers", {}):
        problems.append(f"驱动 {driver} 未抓包验证（档案已验证: {list(profile.get('drivers', {}))}）")
    engine_types = (profile.get("engine") or {}).get("object_types", [])
    for t in object_types or []:
        if t not in profile.get("object_types", []) and t not in engine_types:
            problems.append(f"控件类型 {t} 未验证（档案已验证: {profile.get('object_types')}；"
                            f"引擎支持: {engine_types}）")
    if problems:
        raise ProfileMismatch("profile 限定门禁拒绝", {"problems": problems, "profile": profile["name"]})
    return True
