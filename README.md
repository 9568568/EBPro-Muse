# EBPro-Muse

给 AI Agent 用的威纶通 EasyBuilder Pro MCP 服务：根据触摸屏方案（点表 + 页面需求）
快速生成/改造 EBPro 工程文件。离线编程生成为主，在线剪贴板微调为辅。
技术路线：**Python 主体 + C# 引擎**。合并一期交付，不分期。

- 产品设计：[PRD.md](PRD.md)
- 技术方案：[TECH.md](TECH.md)
- 设计方案全文：[DESIGN.md](DESIGN.md)
- .emtp 文件结构反编译记录：[docs/EMTP_FORMAT.md](docs/EMTP_FORMAT.md)
- 路线图（四项同类项目借鉴的排期与许可证边界）：[ROADMAP.md](ROADMAP.md)
- 同类项目对比与借鉴结论：[docs/ecosystem-comparison.md](docs/ecosystem-comparison.md)
- 案例 XP1000C→MT8106iE 转换全过程：[docs/case-xp1000c-to-mt8106ie.md](docs/case-xp1000c-to-mt8106ie.md)
- XP1000C 转换脚本：[examples/xp1000c-conversion/](examples/xp1000c-conversion/README.md)

## 三条入口

1. **点表生成**：导入点表/报警表 → 五页规格 → HTML 预览确认 → 离线生成工程 →
   lint + 绑定审计 → 官方编译验收 → 打包交付。
2. **已有工程改造**：.emtp 容器解包剖视（`eb_emtp_inspect`）→ 无损往返自检
   （`eb_emtp_verify`）→ 字段级改写/在线逐窗粘贴微调 → 编译 → 交付。
3. **只做校验**：对规格跑 `eb_lint` + `eb_binding_audit`，不动工程。

提示词示例见 [examples/prompts.md](examples/prompts.md)。

## 快速开始

要求 Python 3.12+（Windows 目标机已验证 3.12.10）。零第三方依赖；
读 Excel 点表可选装 `openpyxl`/`xlrd`。

```bash
python -m ebpro_claude doctor        # 环境自检
python -m ebpro_claude capabilities  # 能力表
python -m ebpro_claude tools         # 29 个工具清单
python -m ebpro_claude build --tags examples/tags.csv --alarms examples/alarms.csv --out spec.json
python -m ebpro_claude preview --spec spec.json --out preview.html
python -m ebpro_claude lint --spec spec.json
python -m ebpro_claude mcp-config    # 输出 MCP 配置 JSON
python -m ebpro_claude               # 启动 MCP stdio 服务（Agent 配置里用）
```

MCP 配置（粘贴到 Agent 配置即用）：

```json
{"mcpServers": {"ebpro-Muse": {"command": "python", "args": ["-m", "ebpro_claude"]}}}
```

## 工具清单（29 个）

- 工程组：eb_project_info、eb_manage_window、eb_paste_objects、eb_read_window、
  eb_compile、eb_simulate、eb_screenshot、eb_backup、eb_generate_project、
  eb_workspace_create、eb_deliver、eb_emtp_inspect、eb_emtp_verify、
  eb_emtp_set_strings
- 点表组：eb_import_tags、eb_import_alarms、eb_tag_lookup、eb_binding_audit
- 画面组：eb_preview_html、eb_build_from_iotable、eb_capture_template、eb_calibrate_geometry
- 界面兜底组：eb_ui_screenshot、eb_ui_click、eb_ui_type、eb_ui_hotkey
- 检查组：eb_lint、eb_doctor、eb_capabilities

离线工具在 Python 内直接执行；在线工具（粘贴/切窗/编译/模拟/截图）经
C# 引擎执行。引擎源码已随仓库发布（上游 hanlele888/weintek-mcp v1.9.0
MIT vendored + 497s/MT8106iP/LS 驱动档案改造），Windows 构建后可用，
见 [engine/README.md](engine/README.md) 与 [engine/PROFILE-497S.md](engine/PROFILE-497S.md)。
引擎 exe 缺失时在线工具返回结构化错误，离线工具不受影响。
引擎元件含 word_lamp/word_switch/option_list、读写分离、安全启用条件
（上游 421s 实机验证；497s+LS 组合待 Windows 实机验证）。

## .emtp 内部格式

容器 = 38 字节头（格式码 + CStringW 版本串 + archive 版本 + 密文长）
+ AES-128-ECB 密文；明文为 MFC CArchive 流，图片资源原样内嵌。
两个真实工程（421s/497s）已实测解包→打包逐字节一致。
细节与证据见 [docs/EMTP_FORMAT.md](docs/EMTP_FORMAT.md)。

## 安全门禁

无损往返、profile 限定、plan/apply + 哈希绑定、隔离副本、官方编译验收、
证据分级（读回/编译/模拟/实机）、背景图保护、破坏性操作显式确认。
不自动下载到屏；下载与试机由工程师确认后手动执行。
只解析/改写自有工程，不绕过工程密码与禁止反编译设置。

## 测试

```bash
python -m unittest discover -s tests -v   # 或 pytest
```

按 AGENTS.md：每次改动编写/更新测试并全部通过才交付，每次改动一个 commit。

## 许可

MIT，见 [LICENSE](LICENSE)。仓库不含现场工程、点表、凭据。
