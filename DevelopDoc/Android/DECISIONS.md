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
