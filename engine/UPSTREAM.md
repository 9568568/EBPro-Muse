# 上游来源（vendored）

- 上游仓库：https://github.com/hanlele888/weintek-mcp
- 纳入版本：v1.9.0（commit c2daa0c8d3ae31ae0f9692d0915cd7ebe6c5a39c，2026-12-26 纳入）
- 许可证：MIT，Copyright (c) 2026 wind.han，全文见 [LICENSE.upstream](LICENSE.upstream)
- 纳入范围：`src/WeintekMcp/`（C# 引擎源码）、`templates/*.bin`（13 个剪贴板母版）、
  `docs/CLIPBOARD_PROTOCOL.md`、`examples/demo_press_station.json`
- 未纳入：上游 README（含自动安装提示词）、CI/Gitee 镜像脚本、batch_demo.py

本目录在此基础上的本地改造（EBPro 497s / MT8106iP / LS 驱动档案）见
[PROFILE-497S.md](PROFILE-497S.md) 与 `patches/`，与上游同步时先重放补丁再核对。

上游 v1.9.0 新增：word_lamp / word_switch（读写分离）/ option_list 原生元件、
全属性读回；v1.8.0：toggle_switch 读写分离、寄存器安全启用条件、全属性
eb_read_window 解码；v1.7.0：多 PLC（OMRON NJ/NX + KEYENCE KV-X）与粘贴前
兼容性预检（cMT / EBPro 版本）。
