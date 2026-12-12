# Find X8s 真机报告模板

设备为 OPPO Find X8s，ColorOS 17 由用户确认。填写实际 Android 版本/API、系统构建号、WebView、ABI、页大小、窗口 dp、网络、耳机与电池策略。可用 Android 设置或授权的 ADB 读取。

```bash
adb shell getprop ro.build.version.release
adb shell getprop ro.build.version.sdk
adb shell getprop ro.build.display.id
adb shell getprop ro.product.cpu.abilist
adb shell getconf PAGE_SIZE
adb shell dumpsys webviewupdate
```

填写日期、APK 版本、源码提交和 SHA256。系统默认电池设置、节省模式及手动允许后台活动分别记录。

| 测试编号 | 起止时间与样本 | 实际结果 | 状态 | 脱敏证据 |
| --- | --- | --- | --- | --- |
| 待填 | 待填 | 待填 | 未执行 | 待填 |

熄屏测试记录自动跨曲次数。失败项记录实际操作、错误和恢复。账号凭据和临时音源 URL 留在设备上。
