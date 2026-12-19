# HyPlayer Music Atlas 安卓移植设计

源码基线是 `Limsym/HyPlayer` 的 `music-atlas` 提交 `ab370d029b11aa335fa44911bfe0c16828cb94c3`。首要验收设备是 OPPO Find X8s / ColorOS 17。开发计划见 [Android 开发文档](Android/README.md)。

## 架构和复用

| 部分 | Android 实现 | 参考 |
| --- | --- | --- |
| 主界面 | Kotlin 和 Compose，歌单、地图、我的、迷你播放器与展开页 | [Windows UWP 工程](../HyPlayer/HyPlayer.csproj) |
| 播放 | Media3 ExoPlayer、MediaSessionService、MediaController | [Windows 播放行为](../HyPlayer/HyPlayControl/HyPlayList.cs) |
| 音乐地图 | Android WebView 加载本地资源，复用现有 HTML、JS、规则与测试 | [地图构建](../MusicAtlasBuild/build-hyplayer-atlas.cjs) |
| 账户和元数据 | Kotlin Provider、Keystore 会话、Room 元数据和 DataStore 设置 | [固定 C# API](https://github.com/HyPlayer/HyPlayer.NeteaseProvider/tree/742fbfad26319384f1a29b1d163a9a7f27045977) |
| 分类存储 | Android 原生原子写入兼容 schema 4，网页缓存可重建 | [Windows 分类状态](../HyPlayer/Pages/MusicAtlasState.cs) |

Windows 工程依赖 UWP、Win2D 和 WebView2。Windows ARM64 配置服务于 Windows 构建。现有 API 库为 .NET Standard 2.0，若 P0 确认协议移植成本超出预算，可比较 .NET for Android 和 Media3 绑定。服务端接口和账号授权由 P0 独立验证。

```mermaid
flowchart LR
    U[Compose] --> C[MediaController]
    W[本地地图 WebView] --> B[AtlasHost]
    B --> C
    B --> D[分类与元数据存储]
    C --> S[MediaSessionService]
    S --> E[ExoPlayer]
    S --> A[音源 Provider]
    S --> Q[队列快照]
```

## 上游功能的移植边界

[上游审查与选型](Android/reports/2026-12-19-upstream.md)对照了 `develop@ddda9f49` 和当前 Android 原型。复用测试场景与数据约束，保留上述模块和协议基线。实施顺序见[路线图](Android/ROADMAP.md)。

| 责任方 | 输入与约束 | 失败时的行为 |
| --- | --- | --- |
| `:core:data` | 账户用稳定用户 ID 分区，歌曲键含来源、类型和原始字符串 ID。有序歌单索引和详情分开保存 | 详情缺项逐首标记，失败保留同账号的有效缓存。退出后拒收旧请求 |
| `:feature:atlas` | 区分歌单快照与分类 revision。播放命令冻结歌单版本、有序选择和起始项 | 旧快照、越界或空选择不改当前队列。筛选和编辑不自动重建播放列表 |
| `:core:playback` | 服务持有实际播放顺序和当前项。按请求代次串行提交队列变更，系统控件与界面共用 MediaSession | 旧回调失效。只有确认的单曲限制允许自动跳过，网络或会话问题保留当前位置。恢复地图队列不扩大选择 |
| `:app` | 迷你播放器、展开页、歌词与当前条目绑定。播放状态以服务为准 | 页面销毁或熄屏停止 UI 工作，服务继续播放。失效的歌词与封面请求不能覆盖新曲 |

## 地图和数据

Windows 与 Android 共用 `MusicAtlasBuild` 的规则和编辑器，构建时生成各自的资源。保留 `ncm-song-<ID>` 字符串 ID、同维度 OR 与跨维度 AND、曲风细类按大类去重投票、全歌单地图计票与筛选结果分离。已有结果区分未分类、待查询和查询失败。类别点击默认浏览，显式播放生成当前结果的独立队列。小面积类别提供等价列表，底部安全区随实际播放器尺寸更新。

桥接采用 `WebViewAssetLoader` 和 `WebViewCompat.addWebMessageListener`，检查固定 HTTPS origin、主框架、消息版本和大小。`play` 验证歌单快照、歌曲集合和起始 ID，保持选择顺序。宿主确认仅代表命令受理，播放状态来自 MediaController。`saveState` 携带 baseRevision，原生原子提交后返回确认。冲突时保留本次编辑并提示。应用登录与地图桥接隔离，桥接消息只包含必要的曲目信息和分类数据。[现有地图宿主](../HyPlayer/Pages/MusicAtlasPage.xaml.cs)

首装可使用 53 首公开个人修正，已有分类保持用户设置。55 首共享气质校正只作为默认结果。平台原始标签保留，人工同维度覆盖优先。空数组表示主动清空，维度缺失表示恢复默认。分类编辑器固定打开时的歌曲。通过系统文件选择器预览、备份及导入 schema 4，兼容已知的网页 schema 3，排除曲目快照。原生 revision 从已提交内容计算。默认合并保留本机同维度设置，显式提供整套替换。[分类数据](../MusicAtlasData/README.md)

## 账户和后台播放

单机登录使用现有参考支持且实测可用的方式。服务只播放账号享有权限的音源，区分完整、试听、不可用和网络失败。会话加密并排除备份，媒体 CDN 请求使用独立客户端。歌曲 ID 与短期媒体 URL 分离，播放时按需解析。队列保存 ID、顺序、播放模式和位置。服务生命周期独立于界面和 WebView，播放中提供系统媒体控件。切歌使用请求代次避免旧响应覆盖，网络恢复有有限重试。强停或重启后由用户触发恢复播放。

ColorOS 17 在默认电池策略下验证熄屏和自动切歌。省电、划掉任务和允许后台活动分别记录。以原生服务、音频焦点和耳机拔出行为为首要验证项。按实际窗口 dp 测试地图，ARM64 和页大小以设备报告为准。[Find X8s 官方参数](https://www.oppo.com/cn/smartphones/series-find-x/find-x8s/specs/) · [Android 后台播放](https://developer.android.com/media/media3/session/background-playback)
