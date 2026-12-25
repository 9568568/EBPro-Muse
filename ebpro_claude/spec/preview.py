"""规格 -> 单文件 HTML 预览（先看后做，确认再生成）。深色工业风。"""
import html

_CSS = """
body{margin:0;background:#11161c;color:#dbe4ee;font-family:'Microsoft YaHei',sans-serif}
.page{margin:24px auto;width:1024px;max-width:96vw}
h2{font-size:15px;color:#8fb8dd;margin:0 0 8px}
.screen{position:relative;background:#1a222c;border:1px solid #33475e;border-radius:8px;overflow:hidden}
.obj{position:absolute;box-sizing:border-box;font-size:13px;border-radius:4px;
 display:flex;align-items:center;justify-content:center;text-align:center;padding:2px}
.background{background:#1a222c;border:none}
.text{justify-content:flex-start;color:#cfe0f0}
.numeric{background:#0d141c;border:1px solid #2e7d6b;color:#57e6b8;font-family:Consolas,monospace}
.bit_lamp{background:#243447;border:1px solid #4a6a8a;border-radius:50%}
.toggle_switch{background:#24506e;border:1px solid #3f87b8;color:#eaf4ff}
.function_key{background:#22384f;border:1px solid #3a5a7a;color:#cfe0f0}
.function_key.active{background:#2e6da4;color:#fff}
.word_lamp{background:#243447;border:1px solid #4a6a8a;color:#cfe0f0}
.word_switch{background:#24506e;border:1px solid #3f87b8;color:#eaf4ff}
.option_list{background:#1c2a3a;border:1px solid #3a5a7a;color:#cfe0f0;justify-content:flex-start}
.set_bit{background:#24506e;border:1px solid #3f87b8;color:#eaf4ff}
.ascii{background:#0d141c;border:1px solid #2e7d6b;color:#57e6b8;font-family:Consolas,monospace}
.rect{background:#1e2c3d;border:1px solid #33475e}
.func_key{background:#22384f;border:1px solid #3a5a7a;color:#cfe0f0}
.alarm_display{background:#141c26;border:1px dashed #8a5a2e;color:#f0c98a;align-items:flex-start}
.meta{color:#7d93a8;font-size:12px;margin:8px 0 24px}
"""


def render_preview_html(spec):
    hmi = spec.get("hmi", {})
    width, height = hmi.get("width", 1024), hmi.get("height", 600)
    scale = min(1.0, 1024 / width) if width else 1.0
    parts = ["<!DOCTYPE html><html lang='zh-CN'><head><meta charset='utf-8'>",
             f"<title>EBPro-Muse 预览 {html.escape(str(hmi.get('model','')))}</title>",
             f"<style>{_CSS}</style></head><body>"]
    for w in spec.get("windows", []):
        parts.append(f"<div class='page'><h2>W{html.escape(str(w['id']))} {html.escape(str(w.get('title','')))}"
                     f"（背景状态 {w.get('background_state')}）</h2>")
        parts.append(f"<div class='screen' style='width:{int(width*scale)}px;height:{int(height*scale)}px'>")
        for o in w.get("objects", []):
            label = o.get("label") or o.get("tag") or o["type"]
            if o["type"] == "numeric" and o.get("tag"):
                label = f"{o['tag']} 0.00"
            if o["type"] in ("word_lamp", "word_switch") and o.get("states"):
                label = " / ".join(o["states"][:4])
            if o["type"] == "option_list" and o.get("items"):
                label = o["items"][0] + " ▾"
            if o["type"] == "alarm_display":
                label = f"报警/事件显示（类别 {o.get('category_range','0-255')}，共 {o.get('alarm_count',0)} 条）"
            cls = o["type"] + (" active" if o.get("active") else "")
            title = html.escape(f"{o['type']} tag={o.get('tag','')} addr={o.get('address','')} "
                                f"x={o['x']} y={o['y']} w={o['w']} h={o['h']}")
            parts.append(
                f"<div class='obj {cls}' title='{title}' style='left:{int(o['x']*scale)}px;"
                f"top:{int(o['y']*scale)}px;width:{int(o['w']*scale)}px;height:{int(o['h']*scale)}px'>"
                f"{html.escape(str(label))}</div>")
        parts.append("</div></div>")
    parts.append(f"<p class='meta'>档案 {html.escape(str(spec.get('profile','')))} · "
                 f"{html.escape(str(hmi.get('model','')))} {width}x{height} · "
                 "预览与生成共用同一规格 JSON；确认后再生成工程。</p></body></html>")
    return "".join(parts)
