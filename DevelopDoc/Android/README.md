# HyPlayer Android 开发文档

目标设备为 OPPO Find X8s，运行用户确认的 ColorOS 17。系统构建号、Android API、WebView 和内存页大小通过设备采集确认。首版覆盖应用内登录、授权歌曲播放、歌单音乐地图、分类连续播放和 Windows 分类文件迁移。

当前可安装版本为 [0.2.1-preview（3）](reports/2026-12-20-preview.md)。支持公开歌单、搜索、音乐地图、逐维度编辑、队列恢复、桌面分类迁移和系统文件选择器。已在三种 x86_64 模拟器环境验证。Find X8s、ColorOS 后台、真实账号和会员曲仍待实测。早期调试版使用独立包名，见 [P0 记录](reports/2026-12-12-p0.md)。

- [技术设计](../Android-Port-Design.md)记录源码基线、复用边界、数据和播放架构。
- [上游 700 个提交评估](reports/2026-12-19-upstream.md)记录优先级、源码证据和不移植的部分，可按 SHA 查询[逐提交索引](reports/2026-12-19-upstream.csv)。
- [路线图](ROADMAP.md)记录阶段交付物、估算和验收条件。
- [开发 TODO](TODO.md)记录任务编号、依赖、进度及证据。
- [开发指南](DEVELOPMENT.md)记录工具链、模块、构建和共用资源。
- [测试与验收](TESTING.md)记录用例及阶段通过条件。
- [决策记录](DECISIONS.md)记录技术取舍和重新评估的条件。
- [真机报告模板](templates/DEVICE-REPORT.md)记录被测版本、环境和结果。
