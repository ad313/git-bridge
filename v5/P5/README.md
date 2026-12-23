# GitBridge V5 · P5 隔离导入、快照与安全快进

2026-12-23 · Windows x64 单机双端验收版 · 停在 P5

[运行程序](release/GitBridge-P5.exe) · [SHA-256](release/SHA256.txt) · [使用与实现](01-运行与实现.md) · [逐项验收](02-逐项验收.md) · [首次与增量记录](03-同步记录.md)

本阶段完成服务端到客户端的单向交接。客户端在「交接包 → 接收与更新」选择文件，可先检查项目、提交、冲突与逐行差异。保存快照后可以取消或继续更新。只有首次检出和当前分支的安全快进会写入工作区。分叉保留快照，没有启用 P6 合并。

## 验收入口

| 检查 | 证据 |
|---|---|
| T07、T08 首次、增量与写入保护 | [核心日志](acceptance.txt) · [真实仓库测试](internal/core/import_test.go) |
| T11 无共同历史、分叉保护 | [分类与隔离实现](internal/core/import.go) · [拒绝记录](acceptance.txt) |
| T15 导入预览与详情 | [六文件用例](range.txt) · [范围测试](internal/core/range_test.go) |
| T19 独立项目、补包、乱序、恢复 | [多项目与控制包](independent.txt) · [旧批次回执](range.txt) · [退出恢复](recovery.txt) · [导出回归](regression.txt) |
| 程序与界面 | [构建](build.txt) · [静态检查](vet.txt) · [桌面宿主](native-results.txt) · [浏览器操作](ui.txt) |

## 九张界面截图

| 操作 | 实测界面 |
|---|---|
| 首次接收 | [空目录导入预览](output/playwright/00-first-preview.png) · [首次检出确认](output/playwright/00-first-checkout.png) |
| 增量预览 | [签名来源与三组文件](output/playwright/01-preview.png) · [汇总](output/playwright/02-summary.png) · [单次提交](output/playwright/03-single.png) |
| 保存与更新 | [已保存快照](output/playwright/04-saved.png) · [快进确认](output/playwright/05-confirm.png) · [取消后继续更新](output/playwright/06-cancel.png) |
| 复核 | [快进后的导入历史](output/playwright/07-history.png) |

截图取自 1440 × 900 的 Chrome，加载生产前端，测试适配器连接 Go 核心和真实临时仓库并代选文件。EXE 另做原生启动和独占检查。界面截图使用三路径增量场景，T15 六路径样本的独立证据见范围测试。

## 阶段边界

T07、T08 按单机双端场景通过。T11、T15、T19 仅登记 P5 覆盖项。未在两台断网设备上复测，未执行物理磁盘写满、真实断电或生产库试用。完整合并、中止和外部处理仍留在后续阶段。

