# Android 开发指南

P0 建立独立 `android/` Gradle 工程。`:app` 负责 Compose 和模块组装，`:core:data` 负责 Provider 与会话，`:core:playback` 负责 Media3 服务，`:feature:atlas` 负责地图宿主。共享地图资源继续从 `MusicAtlasBuild` 生成。协议参考提交固定为 `742fbfad26319384f1a29b1d163a9a7f27045977`。

P0 锁定 JDK 21、Gradle 8.13、AGP 8.12.3、SDK 36 和 Build Tools 35.0.0，最低 API 29。依赖版本记录在 [版本目录](https://github.com/Limsym/HyPlayer/blob/android/p0/android/gradle/libs.versions.toml)。检出 `android/p0` 后从 `android/` 运行 `./gradlew :app:assembleDebug testDebugUnitTest lintDebug`，APK 位于 `app/build/outputs/apk/debug/app-debug.apk`。Windows 使用 `gradlew.bat`。设备实测步骤见 [P0 验收记录](reports/2026-12-12-p0.md)。

## 构建 0.2.1 预览版

在项目根目录使用 Node 22 生成手机资源。装有 Windows 工程的完整仓库可分别生成两套页面。纯 Android 源码包只需带 `--android` 的那一步。生成器会读取同级 `MusicAtlasData`。生成的 HTML 和分类种子已随源码保存，可直接离线使用。

```powershell
node MusicAtlasBuild/build-hyplayer-atlas.cjs --android
Set-Location android
.\gradlew.bat --no-daemon :app:assemblePreview testDebugUnitTest lintDebug :app:lintPreview
.\gradlew.bat :core:data:assembleDebugAndroidTest :core:playback:assembleDebugAndroidTest :feature:atlas:assembleDebugAndroidTest
python -B -m unittest discover -s tools -p 'test_*.py'
python tools/check_apk.py app/build/outputs/apk/preview/app-preview.apk
```

Windows 的 Gradle 项目路径应只含 ASCII 字符。解压在短路径下能避开部分 Android 工具的路径限制。Linux 使用 `./gradlew`。首次构建需要下载依赖。已缓存依赖时可加 `--offline`。工具链为 JDK 21、Gradle 8.13、AGP 8.12.3、Kotlin 2.2.10、SDK 36、Build Tools 35.0.0。目标 ABI、页面大小和签名须另用设备和 SDK 工具核对。

- `preview` 与当前 `debug` 都使用 `io.github.limsym.hyplayer.preview`。预览包关闭调试，沿用本机构建环境的调试签名。另一台机器会生成自己的签名，通常无法原位更新本机预览包。请先导出分类。更早的 0.1.0-p0 使用 `.debug`，两者数据独立。
- `:core:data` 管理会话代次、账号分区、目录详情和公共标签。Room 结构记录在 `core/data/schemas`。音源 URL 仅保留于内存，真实登录材料不进入测试样本。
- `:core:playback` 由 Media3 服务持有播放状态。选择、队列条目标识、实际随机顺序、位置、访问范围和版本共同决定恢复行为。
- `:feature:atlas` 使用本地应用资源、限定主框架的消息桥和 schema 4 分类。原生保存成功后才确认版本。导入上限为 4 MiB。收集问题样本前请移除个人分类、私有歌单、身份和路径。

## 共享地图测试

共享资源变更使用 `node MusicAtlasBuild/build-hyplayer-atlas.cjs` 生成，再在 `MusicAtlasBuild` 安装 Playwright 并运行 `npm test`。发布构建记录包名、签名、版本、APK SHA256、源码提交和测试环境。账号资料和签名私钥留在设备或受保护的构建环境。
