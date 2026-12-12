# Android 开发指南

P0 建立独立 `android/` Gradle 工程。`:app` 负责 Compose 和模块组装，`:core:data` 负责 Provider 与会话，`:core:playback` 负责 Media3 服务，`:feature:atlas` 负责地图宿主。共享地图资源继续从 `MusicAtlasBuild` 生成。协议参考提交固定为 `742fbfad26319384f1a29b1d163a9a7f27045977`。

P0 锁定 JDK 21、Gradle 8.13、AGP 8.12.3、SDK 36 和 Build Tools 35.0.0，最低 API 29。依赖版本记录在 [版本目录](https://github.com/Limsym/HyPlayer/blob/android/p0/android/gradle/libs.versions.toml)。检出 `android/p0` 后从 `android/` 运行 `./gradlew :app:assembleDebug testDebugUnitTest lintDebug`，APK 位于 `app/build/outputs/apk/debug/app-debug.apk`。Windows 使用 `gradlew.bat`。设备实测步骤见 [P0 验收记录](reports/2026-12-12-p0.md)。

共享资源变更使用 `node MusicAtlasBuild/build-hyplayer-atlas.cjs` 生成，再在 `MusicAtlasBuild` 安装 Playwright 并运行 `npm test`。发布构建记录包名、签名、版本、APK SHA256、源码提交和测试环境。账号资料和签名私钥留在设备或受保护的构建环境。
