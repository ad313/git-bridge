# GitBridge V5 · P4 离线交接与导出

2026-12-23 · Windows x64 单机验证版 · 本阶段止于 P4

[下载本地 EXE](release/GitBridge-P4.exe) · [校验值](release/SHA256.txt) · [使用与复验](01-运行与实现.md) · [逐项验收](02-逐项验收.md) · [对象与流量报告](03-对象与流量.md)

服务端选一个已授权项目，可同时导出多个分支。客户端可发送已有仓库的版本目录。两端可以交换纯控制包。只有在确认全量及适用的超预算提示后才能发布。发布后的原件、批次和固定范围可在发件箱复核。

**范围**　T05、T06 按单机用例验证。T15、T19 只记录导出侧结果。客户端代码包导入、快照和快进不在本版中，未进入 P5。未做双机或生产仓库测试。

## 界面证据

| 操作 | 实测截图 |
|---|---|
| 勾选分支与确认 | [01 首包](output/playwright/01-full.png) · [02 双分支及独立超预算确认](output/playwright/02-shared.png) |
| 使用已有基础 | [03 读取版本目录后的增量](output/playwright/03-delta.png) |
| 切换对比 | [03 汇总 A → D](output/playwright/03-summary.png) · [04 单提交 B → C](output/playwright/04-commit.png) |
| 交付和重取 | [04 同批发布前](output/playwright/04-confirm.png) · [05 发件箱](output/playwright/05-outbox.png) · [06 已转交且对端未确认](output/playwright/06-transfer.png) · [07 导出历史固定范围](output/playwright/07-history.png) |

截图由 Chrome 在 1440 × 900 下加载生产前端，连接测试进程中的 Go 核心和隔离 Git 仓库。文件选择由测试适配器提供，临时路径用 %TEMP% 表示。正式程序单独执行了[原生窗口检查](native-results.txt)。

## 可复核材料

- [全量包](samples/full.gbx)、[增量包](samples/delta.gbx)、[版本目录](samples/catalog.gbx)、[纯回执](samples/received.gbx)及[测试基础](samples/basis.bundle)。独立测试身份签发，不能直接用于其他配对。
- [协议校验](internal/core/wire.go) · [对象核对](internal/core/pack.go) · [控制消息](internal/core/control.go) · [导出与发件箱](internal/core/export.go) · [交接包页面](src/Exchange.vue)
- [P0 样包](wire.txt) · [V4 互操作](interop.txt) · [单机验收](acceptance.txt) · [独立样包复验](samples-check.txt) · [控制包乱序测试](control.txt) · [浏览器验收](ui-recheck.txt) · [回归](regression.txt)
