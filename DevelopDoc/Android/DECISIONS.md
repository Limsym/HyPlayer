# Android 决策记录

| 编号 | 决策 | 复核条件 |
| --- | --- | --- |
| ADR-001 | Kotlin、Compose、Media3、本地地图 WebView | P0 账号、音源和系统播放验证 |
| ADR-002 | MediaSessionService 持有队列和播放器 | 需要系统浏览库时评估 MediaLibraryService |
| ADR-003 | 原生分类文件为权威，schema 4 用于交换 | P1 验证版本冲突与 schema 3 迁移 |
| ADR-004 | App 直接调用必要的网易云接口 | 记录实测接口、挑战和账号授权的区别 |
| ADR-005 | Find X8s / ColorOS 17 为首要验收机 | 系统 OTA、WebView 和目标 SDK 变化 |
| ADR-006 | P0 验证并锁定工具链 | 构建与真机 API 证据齐备 |
| ADR-007 | 首版通过同签名 APK 覆盖安装 | P2 发布验收 |
| ADR-008 | [上游评估](reports/2026-12-19-upstream.md)采用行为与测试用例。保留 Kotlin Provider、单一 Media3 服务和现有协议基线 | 固定样本不兼容或已授权实机请求失败时，逐接口复核 |
| ADR-009 | 地图播放冻结显式选择及顺序，恢复优先读取已验证的队列快照 | P1 选曲、重排和 P2 进程恢复验收 |
