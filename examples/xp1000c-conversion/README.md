# XP1000C → 威纶通转换脚本

案例背景与全过程见
[docs/case-xp1000c-to-mt8106ie.md](../../docs/case-xp1000c-to-mt8106ie.md)。
脚本只处理你自己的工程文件；现场工程、点表不随仓库发布。

## 流水线

```bash
pip install access-parser   # 读 MCGS Jet 数据库

# 1. 扒原屏：窗口/变量/通道/报警 -> extracted.json
python extract_mce.py <input.MCE> <work_dir>

# 2. 通道->变量映射（--anchor 为设备变量表最后一个变量名）
python mapping_channels.py <input.MCE> <work_dir> --anchor <last_var_name>

# 3. 生成规格：spec.json / tags.csv / alarms.csv / coverage.json
python build_spec.py <work_dir> --model MT8106iE --width 1024 --height 600

# 4. 用 EBPro-Muse 校验与预览
python -m ebpro_claude lint --spec <work_dir>/spec.json
python -m ebpro_claude preview --spec <work_dir>/spec.json --out <work_dir>/preview.html
```

版式是按变量重排的网格布局，不是原画面像素复刻（控件精确
坐标/位图背景/按钮动作未解码）；覆盖率看 coverage.json，
未进画面的变量仍全量在 tags.csv。

## 可选：用 emtp-toolkit 生成 .emtp

`build_with_toolkit_ls.py` 用第三方 emtp-toolkit
（taozhejun/ebpro-hmi-toolkit，MIT，wheel-only）的 SDK 新建
MT8106iE 工程并注入 LS 驱动（driver_id=92，
PW_Bit=1 / MW_Bit=2 / D=9 标定）。

- 只在隔离 venv 安装；**绝不运行其 install-ai 命令**
  （会写 AI 技能目录）。
- 它对 EBPro 6.09 工程往返失败，不要拿它改老模板；
  本脚本只新建工程。
- 先 `--small` 小试核地址槽编码，再全量生成。
- 生成物未经 EBPro 打开编译验证前**不得直接下载上机**：
  先编译 + 离线模拟逐窗核地址（LS 位地址点分写法、
  串口参数均为待核对假设）。

```bash
python build_with_toolkit_ls.py <work_dir> <out.emtp> --small
python build_with_toolkit_ls.py <work_dir> <out.emtp>
```

不走 toolkit 时，交付路线是 Windows 上用本仓库 C# 引擎
逐窗剪贴板粘贴（先单元件验 LS 地址格式，再批量/回读/
编译/模拟）。
