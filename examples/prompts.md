# Agent 提示词示例

## 点表生成（新设备配屏）
> 用 EBPro-Muse：先 eb_doctor 确认档案匹配，导入 examples/tags.csv 与 alarms.csv，
> eb_build_from_iotable 生成五页规格，eb_preview_html 出预览给我确认；
> 我确认后用已验证模板工程 eb_generate_project 生成，eb_lint + eb_binding_audit
> 校验，最后 eb_deliver 打包并标注证据等级。下载上机我自己来。

## 已有工程改造
> 用 EBPro-Muse 打开现有工程：eb_project_info 看哈希与无损状态，
> eb_read_window 读回 W11 元件与规格比对几何，偏差用 eb_calibrate_geometry 出修正清单，
> 逐窗建窗→切窗核对→粘贴→截图确认，背景图只引用正确状态不改共用状态。

## 只做校验
> 用 EBPro-Muse 对这份规格跑 eb_lint 和 eb_binding_audit，
> 报告越界/重叠/地址非法/背景状态号误引/错绑漏绑，不要改工程。
