# C# 引擎（在线操作）

引擎源码在本目录 `src/`（上游 hanlele888/weintek-mcp v1.9.0，MIT，
497s/MT8106iP/LS 改造见 PROFILE-497S.md 与 patches/）。
在 Windows 目标机发布到本目录：

```
dotnet publish engine/src/WeintekMcp/WeintekMcp.csproj -c Release -o engine
```

模板在 `engine/templates/`（14 个 .bin）。Python 主体经 MCP stdio
JSON-RPC 调用：initialize 握手后 tools/call，工具名 eb_*，
参数为引擎口径（windowId/templateName/saveFirst 等，Python 层做翻译）。

引擎负责：剪贴板模板变形 + 版本档案注入、read_window 全属性反向解码、
窗口切换/粘贴、官方编译、离线模拟、截图、界面兜底（点击/输入/快捷键）、
模板抓取与几何校准。引擎不做离线生成，避免双份逻辑。

已实测基线：EBPro V6.10.02.497s + MT8106iP + LS XBM/XBC/XGK CPU DIRECT
（驱动 ID 92、PW_Bit=1、MW_Bit=2、剪贴板头版本号 495、机型标志 0x002C）。

引擎缺失时在线工具返回结构化 `engine_unavailable` 错误，离线工具不受影响。
