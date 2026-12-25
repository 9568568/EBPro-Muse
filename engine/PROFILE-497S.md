# EBPro-Muse 引擎档案：497s / MT8106iP / LS 驱动

上游 v1.9.0（421s 基线）之上重做的本地改造，补丁见
`patches/0001-ls-497s-profile.patch`（路径为本仓库相对路径；同步新上游时
先纳入上游再重放此补丁，冲突处以本文为准逐项核对）。

## 已落代码（本机未编译验证，见文末）

| 改造点 | 上游对应位置 | 实现 |
|---|---|---|
| LS 驱动 ID 92 | `EbClipboardEngine.KnownDriverIds` | 新增 `LsDevice = "LS XBM/XBC/XGK CPU DIRECT"` = 92；`NormalizeDeviceName` 认 LS 别名；`ResolveDriverId` 认 LS 名称（此前未知设备一律回退 KEYENCE 587，会写错驱动） |
| LS 地址类型码 PW_Bit=1 / MW_Bit=2 | `PatchPartAddress` 主槽、toggle/word_switch 写入槽、`PatchEnableCondition` 启用槽、`DecodeDevTypeCode` | `addrType` 为 `PW/PW_BIT/P` → 1，`MW/MW_BIT/M` → 2，且不走 CIP 符号路径（0xC1）；读回 0x01/0x02 解为 PW_Bit/MW_Bit。仅当 device 为 LS 时生效 |
| 剪贴板头版本 495 / 机型标志 0x002C | `BuildClipboardBlob` 头部 0x10 / 0x14 | 环境变量 opt-in 覆盖：`WEINTEK_MCP_HEADER_VERSION`、`WEINTEK_MCP_MODEL_FLAG`；默认不动模板字节 |

用法：元件 `device` 设 `"LS XBM/XBC/XGK CPU DIRECT"`（或别名 `LS`），
`addrType` 设 `PW_Bit`/`MW_Bit`，`address` 填 LS 地址；读写分离与安全启用
条件同理用 `writeDevice/writeAddrType`、`enableDevice/enableAddrType`。
Python 侧粘贴时默认把档案驱动作为 `plcDeviceName` 传给引擎。

## 待 Windows 实机核对（不要当已验证）

1. **497s 粘贴 421s 母版**：上游 13 个模板在 V6.10.02.421s 抓取，剪贴板头
   版本 493（0x10 处 `ED 01`）。原改造版在 497s 实测粘贴成功时头版本为
   495。493 头粘进 497s 是否被接受未验证；若被拒，先试
   `WEINTEK_MCP_HEADER_VERSION=495`，再不行在 497s 上用
   `eb_capture_template` 逐个重抓母版替换 `templates/`。
2. **机型标志 0x002C 的偏移**：档案记录 MT8106iP 机型标志 0x002C，但上游
   协议文档称 0x14..0x17 为机型/系列标志，模板该处值为 `62 00 08 00`，
   与 0x002C 对不上，0x002C 究竟写在哪一偏移未确认。故默认不写；
   `WEINTEK_MCP_MODEL_FLAG` 仅供实机 A/B 试验，确认前不要在生产工程启用。
   MT8106iP 属 iP 系列，上游母版即 MT/iE/iP 系列，粘贴前预检只拦 cMT。
3. **LS 地址字长/格式**：PW/MW 的地址字符串格式、字元件 wordLen、
   numeric 动态限制槽的 LS 类型码未在上游代码中找到对应实现，未编造；
   动态限制（limitDevice=LS）目前仍走 CIP 类型码，实机验证前不要用。
4. **引擎构建与在线全流程**：本机无 .NET SDK / EBPro，未编译、未粘贴、
   未编译工程、未模拟。Windows 上 `dotnet publish` 后须逐项实测：
   doctor 引擎就位、LS 位/字元件粘贴、读写分离、安全启用、word_lamp/
   word_switch/option_list、读回、官方编译、离线模拟。
