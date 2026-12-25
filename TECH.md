# EBPro-Muse 技术方案

版本：v1.0（2026-12-25）
依据：PRD.md（产品设计文档）。技术路线：Python 主体 + C# 引擎。

## 1. 总体架构

```
Agent (Muse/Codex/Muse)
   │ stdio JSON-RPC (MCP)
   ▼
Python 主体 ebpro_claude/
   ├─ server.py        MCP 协议层（stdio JSON-RPC，工具注册/分发）
   ├─ tools/           工具实现（工程/点表/画面/界面兜底/检查五组）
   ├─ offline/         .emtp 解析与生成（无损门禁、profile 限定）
   ├─ spec/            规格 JSON 模型、五页布局生成、HTML 预览
   ├─ iotable/         点表导入（CSV/Excel）、标签/报警解析
   ├─ lint/            地址/布局/绑定校验
   ├─ profiles/        版本档案 JSON（机型/EBPro 版本/驱动/编码）
   └─ engine_client.py C# 引擎子进程客户端（JSONL 通信）
        │ stdin/stdout JSONL
        ▼
C# 引擎 WeintekMcp.exe（上游 hanlele888/weintek-mcp v1.9.0 vendored）
   ├─ 剪贴板引擎：模板变形 + 版本档案注入
   ├─ read_window 全属性反向解码
   └─ EBPro 桥：窗口切换、粘贴、编译、模拟、截图
        ▼
   EasyBuilder Pro（本机）
```

分工原则：离线能做的全在 Python（解析、生成、校验、预览、点表）；必须碰 Windows/EBPro 的走 C# 引擎（剪贴板、窗口、编译、模拟、截图）。两边以规格 JSON 为唯一数据契约。

## 2. Python 主体

- 版本：Python 3.12+（目标机已装 3.12.10）。
- 依赖最小化：标准库为主；Excel 读取用 openpyxl（xlsx）/ xlrd（xls）；其余不引入重型框架。
- MCP 协议：自实现 stdio JSON-RPC 层（initialize / tools/list / tools/call），不依赖 MCP SDK 版本变动。
- 配置：JSON 文件（工程路径、档案选择、引擎路径），不写死。

### 模块职责
| 模块 | 职责 | 关键约束 |
|---|---|---|
| server | 协议层、工具注册、错误回读 | 每工具执行后附回读结果 |
| offline | .emtp 容器/对象解析、克隆生成、改造 | 无损往返门禁、profile 限定、未知字段保留 |
| spec | 规格模型、五页布局、HTML 预览 | 规格 JSON 唯一源，预览与生成共用 |
| iotable | 点表/标签/报警导入 | _32U/_32F 格式推断、近名防错 |
| lint | 越界/重叠/地址/背景状态号/绑定审计 | 离线运行，不依赖 EBPro |
| profiles | 版本档案加载与校验 | 档案化，升级只加档案不改代码 |
| engine_client | 引擎进程管理、JSONL 请求/响应、超时 | 引擎崩溃可重启，错误透传 |

## 3. C# 引擎

- 来源：上游 hanlele888/weintek-mcp v1.9.0（MIT）源码 vendored 于 `engine/src/` + `engine/templates/`（13 母版），.NET 10 单文件发布；本地改造补丁 `engine/patches/0001-ls-497s-profile.patch`。
- 档案：EBPro V6.10.02.497s + MT8106iP + LS CPU DIRECT（驱动 ID 92、PW_Bit=1、MW_Bit=2、剪贴板头版本号 495、机型标志 0x002C）。原改造版曾实测粘贴编译；v1.9 同步后该组合未实机验证，待核对项见 engine/PROFILE-497S.md。
- 接口：MCP stdio JSON-RPC（initialize 握手后 tools/call）；工具名沿用现有 eb_* 命名，Python 侧做映射与参数校验。获取/构建见 engine/README.md。
- 引擎只做在线操作，不做离线生成，避免双份逻辑。

## 4. 数据契约

### 规格 JSON（唯一源）
```json
{
  "profile": "ebpro-497s-mt8106ip",
  "hmi": {"model": "MT8106iP", "width": 1024, "height": 600},
  "devices": [{"name": "LS XBM/XBC/XGK CPU DIRECT", "com": "COM1", "baud": 115200}],
  "windows": [
    {"id": 11, "title": "运行总览", "background_state": 9,
     "objects": [
       {"type": "numeric", "x": 100, "y": 80, "w": 120, "h": 40,
        "tag": "温度_32F", "format": "32-bit Float", "decimals": 2}
     ]}
  ]
}
```
几何锁死：x/y/w/h 全部绝对值，不随文字变形。

### 版本档案 JSON
```json
{
  "name": "ebpro-497s-mt8106ip",
  "ebpro_version": "V6.10.02.497s",
  "clipboard_header_version": 495,
  "model_flag": "0x002C",
  "drivers": {"LS XBM/XBC/XGK CPU DIRECT": 92},
  "device_type_codes": {"PW_Bit": 1, "MW_Bit": 2}
}
```

### plan/apply
批量写操作先 plan：输出计划文件（目标、清单、几何、地址、源文件 SHA256）；apply 时校验哈希，不一致拒绝。输出新文件，不覆盖源工程。

## 5. 工具清单

工程组：eb_project_info、eb_manage_window、eb_paste_objects、eb_read_window、eb_compile、eb_simulate、eb_screenshot、eb_backup、eb_generate_project（离线生成）、eb_workspace_create、eb_deliver
点表组：eb_import_tags、eb_import_alarms、eb_tag_lookup、eb_binding_audit
画面组：eb_preview_html、eb_build_from_iotable、eb_capture_template、eb_calibrate_geometry
界面兜底组：eb_ui_screenshot、eb_ui_click、eb_ui_type、eb_ui_hotkey
检查组：eb_lint、eb_doctor、eb_capabilities

## 6. 安全门禁实现

1. 无损往返：offline 解析后立即序列化比对，不一致拒绝编辑。
2. profile 限定：档案不匹配直接报错并说明缺什么。
3. plan/apply + 哈希绑定（见第 4 节）。
4. 隔离副本：workspace 目录编辑，deliver 输出新目录+SHA256 清单。
5. 官方编译验收：生成后自动调引擎 eb_compile + eb_simulate 截图。
6. 证据分级：交付报告标注读回/编译/模拟/实机等级。
7. 背景图保护：只引用正确状态或新增状态，禁止改共用状态；清窗默认保留背景。
8. 破坏性操作显式确认参数。

## 7. 测试策略

按 AGENTS.md：每次改动编写/更新测试，全部通过才交付；每次改动一个 commit。

- 单元测试：pytest，覆盖规格模型、点表解析、lint、档案加载、plan/apply 哈希校验。
- 回归测试：合成工程（无现场数据）离线生成→无损往返→lint→（有 EBPro 时）编译。
- 引擎契约测试：JSONL 请求/响应格式、超时与重启。
- 每版档案附验证摘要：机型、EBPro 版本、驱动、编译结果、截图。

## 8. 目录结构

```
EBPro-Muse/
├─ README.md / PRD.md / DESIGN.md / TECH.md / AGENTS.md
├─ ebpro_claude/          Python 主体
│  ├─ server.py
│  ├─ tools/ offline/ spec/ iotable/ lint/ profiles/
│  └─ engine_client.py
├─ engine/                C# 引擎源码（src/ + templates/ + patches/，构建产物 dist/）
├─ tests/                 pytest 测试与合成工程
└─ examples/              点表示例、规格示例、Agent 提示词示例
```

## 9. 分发

- 方式一：Python 3.12+ 源码运行（pip install 或直接 python -m ebpro_claude）。
- 方式二：PyInstaller 打包 exe（后续评估杀毒误报）。
- C# 引擎单文件随包附带，免装 .NET 运行时（standalone）。
- 安装命令输出 MCP 配置 JSON，粘贴到 Agent 配置即用。

## 10. 风险

- .emtp 内部格式未公开：靠无损门禁+profile 限定+官方编译验收控制风险，未知结构拒绝。
- EBPro 升级改剪贴板格式：新版本先 capture 抓样本+calibrate 校准，再新增档案。
- cMT 系列格式不同：单独抓包验证前不支持，capabilities 明示。
- Python 分发：目标机需装 Python 3.12（已验证 winget 可装）。

## 11. .emtp 容器与 CArchive 实现（2026-12-25 追加）

- `offline/container.py`：容器头解析、AES-128-ECB 解包/打包、0x54+0x00 填充、
  无损往返验证（门禁 1 真实现）。
- `offline/aes_ecb.py`：AES-128-ECB 多后端（pycryptodome/cryptography/
  Windows BCrypt/OpenSSL EVP/纯 Python 兜底），零强制依赖。
- `offline/carchive.py`：CStringW/std::wstring 读取、锚点扫描、内嵌资源扫描、
  控件类型码候选统计。
- 工具新增 eb_emtp_inspect / eb_emtp_verify / eb_emtp_set_strings（共 29 个）。
- 格式证据与未摸清项见 docs/EMTP_FORMAT.md；字段级改写走跨度替换+回读比对。
