# Android 开发指南

P0 建立独立 `android/` Gradle 工程。`:app` 负责 Compose 和模块组装，`:core:data` 负责 Provider 与会话，`:core:playback` 负责 Media3 服务，`:feature:atlas` 负责地图宿主。共享地图资源继续从 `MusicAtlasBuild` 生成。协议参考提交固定为 `742fbfad26319384f1a29b1d163a9a7f27045977`。

初始 SDK 建议为 minSdk 29、compileSdk 36、targetSdk 36，P0 锁定实际工具链。Android API 和 ColorOS 的版本号独立记录。计划从 `android/` 运行 `./gradlew :app:assembleDebug testDebugUnitTest lintDebug`，仪器测试使用 `./gradlew connectedDebugAndroidTest`。Wrapper 随 P0 工程提交。Windows 使用 `gradlew.bat`。

共享资源变更使用 `node MusicAtlasBuild/build-hyplayer-atlas.cjs` 生成，再在 `MusicAtlasBuild` 安装 Playwright 并运行 `npm test`。发布构建记录包名、签名、版本、APK SHA256、源码提交和测试环境。账号资料和签名私钥留在设备或受保护的构建环境。
