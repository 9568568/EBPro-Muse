# C# 引擎（在线操作）

在线工具（剪贴板粘贴/切窗/读回/官方编译/离线模拟/截图/界面兜底/模板抓取）
由独立的 C# 引擎 `WeintekMcp.exe` 执行。**引擎源码已随仓库发布**
（`src/WeintekMcp/` + `templates/` 13 个母版），Windows 上构建后即可用；
缺引擎 exe 时离线工具全部可用，在线工具返回结构化 `engine_unavailable`
错误并附获取提示。

## 来源与档案

- 上游：hanlele888/weintek-mcp **v1.9.0**（MIT，vendored，见
  [UPSTREAM.md](UPSTREAM.md) 与 [LICENSE.upstream](LICENSE.upstream)）。
  v1.9 新增 word_lamp / word_switch（读写分离）/ option_list、全属性读回；
  v1.8 寄存器安全启用条件；v1.7 多 PLC 与粘贴前兼容性预检（cMT/版本）。
- 本地改造：EBPro V6.10.02.497s + MT8106iP + LS XBM/XBC/XGK CPU DIRECT
  （驱动 ID 92、PW_Bit=1、MW_Bit=2），见 [PROFILE-497S.md](PROFILE-497S.md)
  与 `patches/0001-ls-497s-profile.patch`。**该组合尚未实机验证**
  （构建/粘贴/编译/模拟待 Windows），待核对项在 PROFILE-497S.md 列明。
- 剪贴板协议细节：[docs/CLIPBOARD_PROTOCOL.md](docs/CLIPBOARD_PROTOCOL.md)。

## 构建（Windows）

前置：Windows 10/11 x64、.NET 10 SDK、本机已装 EasyBuilder Pro。

```powershell
cd engine
dotnet publish src\WeintekMcp\WeintekMcp.csproj -c Release -r win-x64 `
  --self-contained true -p:PublishSingleFile=true -o dist
```

产物 `dist\WeintekMcp.exe` 会被自动发现（也认 `engine\WeintekMcp.exe`，
或在 `ebpro-claude.json` 里指定 `"engine_path"`）。母版在 `templates/`，
csproj 构建时自动拷到输出目录；也可设环境变量
`WEINTEK_MCP_TEMPLATES_DIR` 指定。

## 验证引擎就位

```powershell
python -m ebpro_claude doctor
```

`engine_source` 项核对源码与母版在位；`engine` 项 `ok: true` 且 detail
显示 exe 路径，即已就位。

## 协议（Python 主体 <-> 引擎）

引擎本身是 MCP stdio 服务，Python 侧 `ebpro_claude/engine_client.py` 以
JSON-RPC 2.0 逐行调用：先 `initialize` 握手 + `notifications/initialized`，
再 `tools/call` 调引擎的 `eb_*` 工具。Python 工具参数（snake_case）在
`tools/registry.py` 翻译为引擎参数（windowId/plcDeviceName/templateName 等）；
粘贴先切窗（引擎粘贴到当前活动窗）再粘，默认传档案驱动为 plcDeviceName。
界面兜底四件套映射：`eb_ui_screenshot` -> `eb_screenshot`，
`eb_ui_click/type/hotkey` -> `eb_ui_action`。引擎响应超时会被终止并在
下次调用时重启；stderr 持续排空保留尾部供诊断。

引擎负责：剪贴板模板变形 + 设备表重建、read_window 全属性反向解码、
窗口切换/粘贴、官方编译、离线模拟、截图、界面兜底、模板抓取。
引擎不做离线生成，避免双份逻辑。不自动下载到屏。
