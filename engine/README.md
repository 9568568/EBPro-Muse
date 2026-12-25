# C# 引擎（在线操作）

在线工具（剪贴板粘贴/切窗/读回/官方编译/离线模拟/截图/界面兜底/模板抓取/
几何校准）由独立的 C# 引擎 `WeintekMcp.exe` 执行。**引擎本体不在本仓库内**，
需要单独获取/构建后放到本目录；缺引擎时离线工具（点表/规格/预览/lint/
绑定审计/.emtp 剖视与字段改写/模板克隆生成/交付打包）全部可用，在线工具
返回结构化 `engine_unavailable` 错误并附获取提示。

## 来源

引擎底子是 hanlele888/weintek-mcp（GitHub 与 Gitee 均有同名仓库）的改造版
weintek-mcp-new，已实测 EBPro V6.10.02.497s + MT8106iP + LS XBM/XBC/XGK
CPU DIRECT（驱动 ID 92、PW_Bit=1、MW_Bit=2、剪贴板头版本号 495、
机型标志 0x002C）。注意：改造版源码目前未随本仓库发布（9568568/weintek-mcp-new
仓库里只有 README/LICENSE），在拿到改造版源码或发布包之前，只能用上游
hanlele888/weintek-mcp 构建，497s/LS 驱动的改造点需在上游代码上重新核对。

## 构建（Windows）

前置：Windows 10/11 x64、.NET 10 SDK、本机已装 EasyBuilder Pro（实测
V6.10.02.497s）。

```powershell
git clone https://github.com/hanlele888/weintek-mcp.git
cd weintek-mcp
dotnet build src\WeintekMcp\WeintekMcp.csproj -c Release -o dist
# 或单文件发布（推荐，免目标机装运行时）：
dotnet publish src\WeintekMcp\WeintekMcp.csproj -c Release -r win-x64 `
  --self-contained true -p:PublishSingleFile=true -o dist
```

把产物 `WeintekMcp.exe` 放到本目录（`engine/WeintekMcp.exe`），模板放
`engine/templates/`。也可以不放本目录，在配置文件 `ebpro-claude.json` 里
指定 `"engine_path": "D:/path/to/WeintekMcp.exe"`，或用
`python -m ebpro_claude --config <配置文件> doctor` 验证。

## 验证引擎就位

```powershell
python -m ebpro_claude doctor
```

输出 checks 里 `engine` 一项 `ok: true` 且 detail 显示引擎路径，即已就位；
`ok: false` 时 detail 会说明未找到（此时离线工具仍可用）。

## 协议（Python 主体 <-> 引擎）

引擎本身是 MCP stdio 服务，Python 侧 `ebpro_claude/engine_client.py` 以
JSON-RPC 2.0 逐行调用：先 `initialize` 握手 + `notifications/initialized`，
再 `tools/call` 调引擎的 `eb_*` 工具。界面兜底四件套在 Python 侧映射：
`eb_ui_screenshot` -> `eb_screenshot`，`eb_ui_click/type/hotkey` ->
`eb_ui_action`（action=click/send_keys）。引擎响应超时会被终止并在下次
调用时重启；引擎 stderr 被持续排空并保留尾部供诊断。

引擎负责：剪贴板模板变形 + 版本档案注入、read_window 全属性反向解码、
窗口切换/粘贴、官方编译、离线模拟、截图、界面兜底（点击/输入/快捷键）、
模板抓取与几何校准。引擎不做离线生成，避免双份逻辑。不自动下载到屏。
