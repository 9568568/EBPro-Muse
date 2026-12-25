# C# 引擎（在线操作）

把现有 weintek-mcp-new 改造版发布为单文件 `WeintekMcp.exe` 放到本目录，
模板放 `engine/templates/`。Python 主体经 stdin/stdout JSONL 调用：

请求：`{"id": 1, "method": "eb_read_window", "params": {"window_id": 11}}`
响应：`{"id": 1, "result": {...}}` 或 `{"id": 1, "error": {"message": "..."}}`

引擎负责：剪贴板模板变形 + 版本档案注入、read_window 全属性反向解码、
窗口切换/粘贴、官方编译、离线模拟、截图、界面兜底（点击/输入/快捷键）、
模板抓取与几何校准。引擎不做离线生成，避免双份逻辑。

已实测基线：EBPro V6.10.02.497s + MT8106iP + LS XBM/XBC/XGK CPU DIRECT
（驱动 ID 92、PW_Bit=1、MW_Bit=2、剪贴板头版本号 495、机型标志 0x002C）。

引擎缺失时在线工具返回结构化 `engine_unavailable` 错误，离线工具不受影响。
