# 同类项目对比与借鉴结论（2026-12-26 审查）

审查对象（gh 核实元数据/README/文件树，只读审查）：

- https://github.com/Wayan123/multi-hmi-agent
- https://github.com/pcyamzguy12138/weintek-hmi-mcp
- https://github.com/qocfick-dotcom/weintek-easybuilder-mcp（SuperEBPro）
- https://github.com/hanlele888/weintek-mcp
- 另评估：https://github.com/taozhejun/ebpro-hmi-toolkit（emtp-toolkit）、
  langsisi/ebpro_hmi_mcp

对比基准 EBPro-Muse：Python 主体 + C# 引擎、29 工具、MIT，
独有 .emtp 离线剖视/无损往返/字段改写，档案为
EBPro 6.10.02.497s + MT8106iP + LS 驱动。

## 对比表

| 维度 | multi-hmi-agent | weintek-hmi-mcp (pcy) | SuperEBPro | weintek-mcp (han) | EBPro-Muse |
| --- | --- | --- | --- | --- | --- |
| 路线 | 多品牌离线检查+UI自动化 | Excel需求→母版组装CMTP | 离线生成+restyle+JS | 在线剪贴板粘贴 | 离线.emtp解析+在线引擎 |
| 工具数 | 6+独立writer | 60 | 36 | 14 | 29 |
| EBPro基线 | 6.10.01.371s英文版 | 未明说，靠厂家底板 | 6.10.02.284s | ≥6.10.02.421s | 6.10.02.497s |
| 许可证 | Apache-2.0 | 自创许可，禁转售/集成 | 无 | MIT | MIT |
| 连真机/下载 | 都不 | 都不 | 都不 | 都不 | 都不 |
| 独有强项 | 安全证据纪律、多品牌 | 工程师工作流、竣工读回 | restyle、JS对象、设计体系 | 元件属性深度、回读解码 | .emtp字段改写、LS档案 |

## 逐个要点

- **Wayan123/multi-hmi-agent**（Apache-2.0）：UI 自动化驱动编辑器，
  不解析 .emtp；强项是四者最严的安全纪律——只读/写入服务分离、
  写入显式 opt-in、预览匹配才许写、失败不自动重试、证据分级
  留档。代码可借，保留 NOTICE。
- **pcyamzguy12138/weintek-hmi-mcp**（自创许可，非开源）：
  产品化最高，prepare/deliver 两段式、竣工 as-built 读回、
  地址反查、工程对比、design-packs。只借工作流思路，不抄代码；
  无测试、单日发布后停更、底板依赖不透明。
- **qocfick-dotcom/weintek-easybuilder-mcp**（无许可证）：
  restyle 保留动作只改版式、JS 对象、设计 token 最强；
  核心能力押在外部 emtp-toolkit 上。只借思路，不抄代码与资产。
- **hanlele888/weintek-mcp**（MIT）：本项目引擎上游，纯在线
  剪贴板路线，元件属性最深。已同步 v1.9.0 进 `engine/`
  （见 ROADMAP P1），改造做成可重放补丁。

## 另评估的两个

- **emtp-toolkit**（taozhejun/ebpro-hmi-toolkit，MIT，只发 wheel）：
  声称可按规格离线生成 .emtp。扫描 97 分 CRITICAL 经人工审查
  主要为误报（纯 Python 可读、零网络；真风险只有其 install-ai
  写技能目录命令，绝不运行）。隔离试用实测：机型表无
  MT8103iE/MT8106iP、驱动表无 LS、对 EBPro 6.09 工程往返失败；
  改 MT8106iE 新建 + SDK 注入 LS 驱动后生成成功。
  结论：可作隔离试用的生成后端候选，但黑盒依赖不进核心路径，
  代码不抄入本仓库。细节见
  [case-xp1000c-to-mt8106ie.md](case-xp1000c-to-mt8106ie.md)。
- **langsisi/ebpro_hmi_mcp**（Apache-2.0）：纯 Python 离线改
  已有控件字段（标签地址/范围/小数位等），不能新增控件/窗口；
  其控件字段标定（地址槽/数值控件）值得借鉴，补本项目
  「只能改字符串」的短板，代码可借、保留 NOTICE。

## 结论

引擎同步 hanlele888（已完成），交付工作流学 pcy，
改版学 SuperEBPro，安全学 Wayan；离线控件合成先评估
toolkit/langsisi 的标定成果再决定自研深度。
排期与许可证边界见 [ROADMAP.md](../ROADMAP.md)。
