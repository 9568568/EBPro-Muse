# EasyBuilder Pro `EBClipboardObject` 二进制协议与自动化参考

> **验证版本**：EasyBuilder Pro V6.10.02.421s（MT / iE / iP 系列）  
> **说明**：所有 `CPartObject` 属性偏移均相对于 `postOffset = LocatePostFlags(body)`（位于 `CPartClassHdr(17B) + subtype(1B) + desc + hdr12 + 3×devStr + meta23 + 3×addrStr` 之后的定长区）。

---

## 1. 零偏移粘贴头协议

`EBClipboardObject` 头部结构中：
- `0x02..0x05`（`uint32`）：粘贴时间戳/唯一戳，每次生成刷新为唯一值；
- `0x0A..0x0D`（`uint32`）：目标 EBPro 主窗口 HWND；
- `0x0E..0x0F`（`uint16`）：源窗口 ID，固定写 **`9999`**，使 EBPro 始终将其识别为跨窗口首次粘贴，从而实现 `(+0, +0)` 像素级精准落位；
- `0x10..0x13`（`uint32`）：EBPro 内部序列化格式版本号（`V6.10.02.421s` 为 `0x01ED = 493`，低版本 EBPro 会拒绝更高版本号）；
- `0x14..0x17`：目标 HMI 机型/系列标志（传统 `MT/iE/iP` 与 `cMT-X` 不同，不可混贴）；
- `0x18..0x27`（4×`int32`）：全部对象的联合包围盒 `(minX, minY, maxX, maxY)`；
- `0x52..`：**动态设备表**（v1.7.0 实机破译）：
  - `uint32 deviceCount`（`Local HMI` + 实际引用到的去重 PLC 驱动数）
  - 每条设备记录：`uint16 nameLen` + `ASCII(deviceName)` + `uint16 driverId` + `0x00`
  - 表尾补 1 字节 `0x00`，紧接 `CObList` 的 `uint16 objectCount`。

已实机验证的驱动 ID 表：

| EBPro 设备名 | 驱动 ID (`uint16` LE) | 地址/标签格式 |
| :--- | :---: | :--- |
| `Local HMI` | `0x00FF` (255) | `LB / LW / RW / RW_A` |
| `KEYENCE KV-8000/KV-X` | `0x024B` (587) | 直接符号名（如 `g_stSys.bRun`） |
| `OMRON EtherNet/IP (NJ/NX Series)` | `0x01BD` (445) | `VAR://` 前缀符号名（如 `VAR://Axis1_ActPos`、`VAR://Prod_Count[0]`） |

---

## 2. CIP / IEC 符号驱动通用数据类型对照表（KEYENCE KV-X & OMRON NJ/NX 共用）

> **实机重大发现**：KEYENCE `KV-8000/KV-X` 与 OMRON `EtherNet/IP (NJ/NX Series)` 在 EasyBuilder Pro 中共用同一套 CIP/IEC 符号 `devTypeCode` 编码表（均已通过 `eb_compile` `0 错误` 实机验证）！
> **避坑**：绝不可向 `numeric` 元件写入 `0xC1 (BOOL)`，否则 EBPro `OnPaste` 会拒绝绑定并将地址清零为 `"0"`。

| PLC 类型 | `meta23[20]` (`devTypeCode`) | `post+0x003` (字长 `uint16`) | `post+0x0AD` (`DataFormat`) | `post+0x13D` | EBPro 显示格式 |
| :--- | :---: | :---: | :---: | :---: | :--- |
| `BOOL` | `0xC1` | `1` | — | — | 位元件（`bit_lamp` / `set_bit` / `toggle_switch`） |
| `SINT` | `0xC2` | `1` | `0x07` | `0x08` | `16-bit Signed` |
| `UINT` | `0x0B` | `1` (16-bit) | `0x06` | `0x08` | `16-bit Unsigned` |
| `INT` | `0xC3` | `1` (16-bit) | `0x07` | `0x08` | `16-bit Signed` |
| `UDINT` | `0x06` | `2` (32-bit) | `0x08` | `0x08` | `32-bit Unsigned` |
| `DINT` | `0xC4` | `2` (32-bit) | `0x09` | `0x08` | `32-bit Signed` |
| `REAL` | `0xCA` | `2` (32-bit) | `0x0A` | `0x08` | `32-bit Float` |
| `LREAL` | `0xCB` | `4` (64-bit) | `0x0A` | `0x08` | `Float` |
| `STRING` | `0xD4` | `N` 字（`2N` 字节） | — | — | `ascii` 字符串（UTF-8） |

`Local HMI` 内部地址 `meta23[20]`：`LB = 0x00`、`LW = 0x08`、`RW = 0x09`、`RW_A = 0x0A`。

---

## 3. `numeric` 位数、线性缩放（内插法）与动态限制

| 偏移 | 类型 | 含义 | JSON 字段 | 说明 |
| :--- | :---: | :--- | :--- | :--- |
| `post+0x009` | `byte` | 上下限模式 | `dynamicLimit` | `0x01`=常数限制，`0x00`=动态限制 |
| `post+0x0AE` | `byte` | 缩放模式 | `scaleMode` | `0`=无，`1`=内插法 |
| `post+0x0AF` | `byte` | 整数位数 | `digits` | `1..10`（默认 `4`） |
| `post+0x0B0` | `byte` | 小数位数 | `decimals` | `0..6` |
| `post+0x0B1` | `double` | 设备下限 | `devMin` | PLC 原始下限 |
| `post+0x0B9` | `double` | 设备上限 | `devMax` | PLC 原始上限 |
| `post+0x0C1` | `double` | 比例最小值 | `scaleMin` | HMI 工程下限 |
| `post+0x0C9` | `double` | 比例最大值 | `scaleMax` | HMI 工程上限 |
| `post+0x0D1` | 变长 | 动态限制地址槽 | `limitAddress` | `devTypeCode(1B) + CString(addr) + wordLen(1B)`；同时 `dev0` 写入限制设备名 |

> **反向解码提示（`ParseClipboardBlob`）**：`numeric`（`0x1D` 可输入 / `0x1E` 只读）在 `post+0x081` 处存有变长 PLC 设备名 CString（如 KEYENCE 20 字符、OMRON 32 字符），解码时必须动态跳过该 CString 定位 `fmtBase`（`dataFormat=+0, scaleMode=+1, digits=+2, decimals=+3, devMin/Max/scaleMin/Max=+4..+35, dynLimitSlot=+36`），随后按固定间隔 `[6,7,0,1,6,1,1,6,2,0]` 跳过 10 个通知辅助 CString 并加 `39` 字节（`0x0E ... sub` 标记）即可确定性命中 `bodyRect`。

**PLC 毫秒 (`DINT`) 转秒 (`s`) 常用配方**：
- `0.000 ~ 9.999 s`：`digits=1, decimals=3, scaleMode=0`（PLC `300` ↔ HMI `0.300`）
- `00.0 ~ 99.9 s`：`digits=2, decimals=1, scaleMode=1, devMin=0, devMax=99900, scaleMin=0, scaleMax=99.9`（PLC `3000` ↔ HMI `03.0`）

---

## 4. `set_bit` & `toggle_switch` 开关模式、读写分离与最短按压时间

- **`toggle_switch`（位状态切换开关，v1.8.0）**：
  - `CPartObject` 子类型 **`0x1B`**（与 `bit_lamp` `0x17` 共享同一属性对话框，模板 `toggleswitch.bin`）。
  - **三槽位设备/地址映射**（双向跨设备实机 `0 错误` 验证）：
    - **读取槽**：`dev1` + `meta23[20]` + `addr0`
    - **写入槽**：`dev0` + `meta23[21]` + `addr1`
    - **安全启用条件槽**：`dev2` + `meta23[22]` + `addr2`
  - **读写分离开关**：**`post+0x07E`**（`0x01` = 读写同地址，`0x02` = `[✓] 读取/写入使用不同的地址`）。
  - **矩形与双态配色**：`bodyRect` 在 `post+0x0B2`，紧接 State 0/1 填充与边框 COLORREF（`rp+17..32`）。
- **开关模式**：`post+0x00E`（`switchMode`，`set_bit` / `toggle_switch` 共用）：
  - `0x00` = `on`（设为 ON）
  - `0x01` = `off`（设为 OFF）
  - `0x02` = `toggle`（切换开关）
  - `0x03` = `momentary`（复归型，按住 ON 松手 OFF）
- **最短按压时间**：**`post+0x05B`**（`holdTimeSec`，`set_bit` / `toggle_switch` 共用）：
  - `0x00` = 未启用
  - `0xF7..0xFF`（有符号 `sbyte` `-9..-1`，即 `tenths - 10`）= `0.1 ~ 0.9 秒`
  - `0x01..0x3C`（`1..60`）= `1 ~ 60 秒`（例如 `2.0s` = `0x02`）

---

## 5. `ascii` 字符元件（KV-X `STRING` / `LW`）

- 模板：`ascii_ro.bin`（`subtype=0x20` 只读）、`ascii_rw.bin`（`subtype=0x1F` 启用输入）
- **地址字长**：**`post+0x003`（`uint16` 小端，`wordCount`）**，单位为 16-bit 字（如 KV-X `STRING[20]` = `10 字` = 20 字节）。
- **权限双字节**：`post+0x5A`（类别码）+ `post+0x5B`（`0x40=无权限隐藏 | 0x20=无权限弹窗`）；未设权限时强制清零为 `0x00/0x00`。

---

## 6. 安全权限、无权限弹窗与 `func_key`

- **权限字节编码**：`byte = classCode | (hide ? 0x40 : 0x00) | (popup ? 0x20 : 0x00)`
  - `classCode`：`0x00=无`, `0x01=A`, `0x02=B`, ..., `0x0C=L`, `0x0D=Admin`
  - `0x40`：无权限时隐藏元件
  - `0x20`：无权限操作此类别时弹出提示窗口（引擎默认开启）
- **偏移位置**：
  - `text` (`0x15`)、`numeric` (`0x1D`/`0x1E`)：`post+0x05D`（启用条件标志在 `post+0x05C`）
  - `bit_lamp` (`0x17`)、`set_bit` (`0x19`)、`toggle_switch` (`0x1B`)、`func_key` (`0x21`)：`post+0x065`（启用条件标志在 `post+0x064`）
  - `ascii` (`0x1F`/`0x20`)：`post+0x5A` + `post+0x5B`（启用条件标志在 `post+0x059`，`bodyRect` 在 `post+0xD1`）
- **安全启用条件（「安全 → 开启/关闭：使用寄存器状态/数值」，v1.8.0）**：
  - 标志字节位于各控件权限字节前 1 字节（`post+0x064` / `post+0x05C` / `post+0x059`），位掩码实机验证：
    - `bit 0` (`0x01`)：`1` = 启用寄存器控制开关
    - `bit 1` (`0x02`)：关闭时隐藏元件 (`disableBehavior = "hide"`)
    - `bit 2` (`0x04`)：关闭时使用灰阶效果显示文字 (`disableBehavior = "gray"`)；`bit 1/2` 均 `0` 为仅禁操作 (`"disable"`)
    - `bit 3` (`0x08`)：`0` = ON 时启用，`1` = OFF 时启用 (`enableWhenOff = true`)
  - 关联寄存器地址固定存入 **`dev2` + `meta23[22]` + `addr2`**（支持 `Local HMI LB` 或任意 PLC 符号 `BOOL`）。
- **`func_key` 切页属性**：
  - `post+0x08D`（`funcMode`）：`0=change`, `1=common`, `2=popup`, `3=close`, `4=back`
  - `post+0x08F`（`uint16`）：`targetWindow`（目标窗口号）

---

## 7. 多状态指示灯 / 多状态切换开关 / 项目选单（v1.9.0）

`word_lamp` (`0x18`)、`word_switch` (`0x1C`) 与 `option_list` (`0x40`) 共用一套变长状态表序列化机制（实机混合粘贴 + `0 错误` 编译 + 全属性回读验证）：

- **总状态数 `S`**：
  - 写入 **`post+0x10`（`uint16`）** 以及 **`bodyRect - 0x1A`（`uint32`）** 两处（两处必须一致，否则多对象拼贴触发 MFC `EOF`）。
  - `word_lamp` / `word_switch`：`S = states.Count`（`2..64`）；`option_list`：`S = items.Count + 1`（自动追加 1 个尾随 `error` 态）。
- **变长状态标志表（`post+0x14`）**：前 2 态每态 8 字节（`01 00 00 01 00 00 00 00`），第 `2..S-1` 态每态 6 字节（`01 00 00 01 00 02`），导致后续所有定长区偏移顺延 **`extra = (S - 2) * 6`**：
  - 安全启用条件：`post + 0x64 + extra`；安全权限：`post + 0x65 + extra`
  - `word_switch` 最短按压时间：`post + 0x5B + extra`；读写分离标志：`post + 0x7E + extra`（`0x01`=同地址，`0x02`=跨设备读写分离，写入槽走 `dev0 + meta23[21] + addr1`）
  - `option_list` 模式：`post + 0x07`（`0x09` = 下拉式选单 `dropdown`，`0x08` = 清单 `list`）；背景色：`post + 0x69 + extra`
- **多状态文字表与尾部图层索引表**：
  - `bodyRect + 0x3F` 起顺序存放 `S` 条状态文字记录（`CStr(text) + CStr(font) + size(1B) + tx(4B) + ty(4B) + color(4B) + align(1B) + 0x00 + (k<2 ? 0x00 : 0x10)`），紧接 37B 零区（含 16B 图片 GUID 清零）与 `0x02` + 512 × 9B `(x, y, 0)` 锚点表。
  - `word_lamp` / `word_switch` 锚点表后为 2 组对称状态颜色索引表：`0x01 + 2 × [01 00 + uint32(S*24) + S*24*4B]`（`option_list` 锚点表后仅 1 字节 `0x00`）。

---

## 8. 扩展新属性的 10 秒 A/B 逆向法

如需为新属性增加支持：
1. 在 EBPro 画布选中原型元件，调用 `eb_capture_template("before")`；
2. 双击控件仅改动目标属性并点确定，调用 `eb_capture_template("after")`；
3. 对齐 `postOffset` 后做字节差分即可 10 秒锁定精确偏移，随后补充进 `EbClipboardEngine.cs` 并在 EBPro 中实机双击复核。

---

## 8. 常见实机避坑清单

1. **路径禁连字符 `-`**：`.emtp` 工程目录和文件名不可包含 `-`（EBPro 资源串 `20050` 硬性限制）。
2. **文字原点为左上角**：EBPro 字体块后的 `(tx, ty)` 永远是左上角绘制起点，不可误传中心点，否则 `OnPaste` 会自动拉伸控件右边界造成遮字。
3. **当前页导航防自切**：在页内切页标签栏中，若 `targetWindow == currentWindow`，应生成纯 `rect + text` 而非 `func_key`，避免点击当前页按钮时触发 EBPro 回跳 `Window 10`。
4. **常用 Win32 `WM_COMMAND` 零坐标命令**：保存 `57603`、全选 `26220`、删除 `26223`、复制 `57634`、粘贴 `57637`、窗口列表 `57648`、`F5` 编译 `33365`、`Ctrl+T` 离线模拟 `25203`。
