# GitBridge V5 · P3 文件范围与差异查看器

2026-12-23 · 真实 Git 只读对比版 · 停在 P3

[Windows x64 程序](release/GitBridge-P3.exe) · [SHA-256](release/SHA256.txt) · [运行与实现](01-运行与实现.md) · [逐项验收](02-逐项验收.md) · [性能记录与 P9 目标](03-性能记录.md)

从工作区选提交，点变更文件查看单提交差异，或点“范围对比”指定共同基线。生产程序内嵌 Vue，复用 P2 的设备、授权和工作区能力。本阶段使用真实 Git 提交驱动四个只读入口，不生成交接包。P4 未启动。

**阶段结果**　T15 数量和端点符合计划，T16 边界样本、T17 浏览交互及 P3 涉及的 T20 检查通过。三组压力样本和首轮性能记录已交付。高负载及连续切换存在等待波动。完整 Windows 冷暖启动和 WebView2 合计峰值仍待复验，不据此判定 P9 达标。真实包四入口一致性按计划在 P8 关闭。

## 截图索引

| 范围 | 证据 |
|---|---|
| A–D 对比 | [01 汇总 · v1 到 v4](output/playwright/01-summary.png) · [02 单提交 C · v2 到 v3](output/playwright/02-commit.png) |
| 文件存在性 | [03 零字节新增](output/playwright/03-empty.png) · [04 新增后删除](output/playwright/04-reverted.png) |
| 降级与纯文本 | [05 二进制](output/playwright/05-binary.png) · [06 超限](output/playwright/06-limit.png) · [07 特殊字符](output/playwright/07-text.png) |
| 5 万行 | [08 第一处](output/playwright/08-long.png) · [09 放大、收折与末行](output/playwright/09-last.png) |
| 分支与压力 | [10 双分支同路径](output/playwright/10-branches.png) · [11 · 1 万条提交](output/playwright/11-load.png) · [12 · 1 千个文件](output/playwright/12-files.png) |
| 1280×720 | [100%](output/playwright/size-1280-1.png) · [150%](output/playwright/size-1280-1.5.png) |
| 1920×1080 | [100%](output/playwright/size-1920-1.png) · [150%](output/playwright/size-1920-1.5.png) |

截图由 Chrome 加载生产前端并连接隔离 Git 测试核心采集。缩放图使用浏览器设备模拟。正式 EXE 另经原生窗口测试。测试仓库每次重建，提交 ID 可在同一轮中交叉核对。

## 源码和复验

[Go 范围与差异](internal/core/viewer.go) · [Vue 查看器](src/Viewer.vue) · [Git 样本](internal/core/viewer_test.go) · [浏览器测试](tests/viewer.cjs) · [构建日志](build.txt) · [宿主检查](native-results.txt)

完整记录、适用边界与未覆盖条件均在以上文档内。无需访问真实业务仓库即可复验。

