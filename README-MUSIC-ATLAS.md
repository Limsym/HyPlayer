# HyPlayer Music Atlas

基于 HyPlayer `2.1.38.6029`（`1fdd8073efaa2cde557d73018f777a698e7a972b`）的非官方集成版本。当前源码版本 `2.1.38.6046`，Windows x64。自用版以 `music-atlas` 的 `ab370d029b11aa335fa44911bfe0c16828cb94c3` 和已有 6044 工作目录为基础。6044 已安装。6045、6046 是本地候选版，尚未进行安装升级验收或公开发布。

此更新包含完整播放器和音乐地图。播放、登录及会员曲目权限继续由 HyPlayer 处理。

## 6046 使用入口

- 欢迎页和主页可粘贴歌单 ID 或网易云音乐完整分享链接。点“试试热歌榜”可直接打开示例地图。首页歌单卡片可打开地图、浏览或播放。删除、公开与取消收藏集中在账号歌单目录，操作前有二次确认。
- “分类文件…”支持导入、导出、恢复备份，无需先加载网页或联网。合并时本机冲突值和主页优先。全部替换会删除文件以外的本机编辑，确认前请先导出。地图和单曲编辑器共用版本检查，旧窗口不能静默覆盖新保存。
- “最近播放 → 导入旧版记录”只在登录且检测到旧数据时出现。旧版记录没有标明账号，请核对归属后再导入。可选择仅导入记录，或一并恢复队列。恢复后等待手动播放。分类跟随本机，歌单缓存、播放快照与历史按账号隔离。
- 本地歌曲可分批扫描、停止、继续使用已发现的文件、按曲名、艺人或专辑筛选。点击结果或“播放筛选”只排入当前可见歌曲。首页和搜索的请求支持取消，翻页失败保留原页。
- 切歌时取消旧的取源和打开任务。新的歌单就绪后再替换队列。私人 FM 退出时还原进入前的顺序和位置。播放页、迷你播放器和系统控件使用同一播放意图。

## 功能

- 歌单页的“音乐地图”打开完整歌单，先显示本机缓存，再检查更新。
- 曲风、气质、来源三维度；支持同维度 OR、跨维度 AND 的组合筛选。
- 网易云曲风保留细分原文；地图按大类计票，编辑器可搜索细类和创建自定义标签。
- 气质接入 15 个网易云标签：放松、治愈、悲伤、平静、活力、思念、浪漫、孤独、欢快、苦情、狂欢、热血励志、自信、抑郁、甜蜜；共享人工校正逐曲增删气质，补充已有的“热烈 / 昂扬”和“神圣 / 仪式”。
- 来源使用本机歌名/专辑/歌手规则初判；手动修改只覆盖同维度。
- 每首歌曲在一个维度的每个不同大类各投一票；折叠票数进入“其它”，“未分类”独立，待查询/查询失败不伪装为无标签。
- 推荐按分类票数累计 90% 展开，有歌曲的类别不超过 10 个时全部展开。
- 大封面播放页与底部播放栏“…”菜单中的“曲目分类”打开小浮窗，与地图共享分类。切歌不改变已打开浮窗绑定的歌曲。

## 安装范围

自用更新包的名称是 `48848aaaaaaccd.HyPlayer`，发布者为 `CN=HyPlayer Team`。它使用本机已有的代码签名证书，适用于相同身份的 x64 安装。更新前退出播放器，保留旧版包并单独备份分类。使用同一发行目录中的 6046 捆绑包更新即可。若身份、版本或信任不匹配，请停止安装并检查来源。

安装包只带仓库中的 53 首人工分类及公开校正规则，首次运行缺少配置时使用。现有有效分类、手动清空的维度和有意清空的配置均受保护。应用不会通过分类文件迁移会话、音频、私有歌单或播放地址。

## 数据与回退

分类主文件是应用 LocalState 下的 `music-atlas-state-v4.json`。写入先校验临时版本，再切换主文件。程序保留上个版本和导入前备份，异常文件会保留到独立位置。歌单与公开标签缓存分开。导出使用 schema 4，支持预览符合既有约束的 schema 3。个人导出文件仅用于本地迁移。

若需回退，先保存数据和当前安装包，核对目标版本的数据兼容性与包身份。本次未在用户环境执行降级、卸载、清缓存或迁移。

## 界面统一（6044）

音乐地图、组合筛选与歌曲分类编辑器采用 HyPlayer 的 Windows 字体、下划线页签、小圆角控件和中性明暗配色。歌曲列表使用交替行底色，移除独立网页的大圆角卡片与衬线标题。类别名保持不小于数量，底部仍为原生播放栏留出滚动空间。

明暗与强调色由原生页面传给地图；播放页分类浮窗共用同一接口。连接 6044 播放器后不再保留独立主题选择，Windows 强调色及页面主题变化会同步。离线预览或旧版宿主保留明暗回退。分类、多票、90% 展开、组合筛选、网易云 ★ 和手动修改优先逻辑不变。

样式入口是 `MusicAtlasBuild/atlas-hyplayer.css`，宿主适配入口是 `atlas-hyplayer-transform.cjs`，原生主题接口是 `Pages/MusicAtlasAppearance.cs`。此次新增主题接口需要编译；之后只调整字体、颜色、间距可继续复用原生二进制的资源更新路径。

新增界面检查：`node MusicAtlasBuild/verify-hyplayer-ui.cjs`（需 Playwright 和 Edge；`EDGE_PATH` 可指定浏览器），默认使用虚构样本。也可依次传入本地歌曲 fixture、分类 state 和截图输出目录；这些私人测试数据无需随源码发布。

## 共享气质校正（6043）

优先级为：本机同维度手动修改（包括清空）＞共享逐曲校正＞网易云原始标签。共享表位于 [`MusicAtlasData/mood-curation.json`](MusicAtlasData/mood-curation.json)，在构建时嵌入地图资源，离线生效。升级后即可采用这些规则，无须导入或覆盖已有个人配置。

首批涉及 55 首具体录音：为 44 首补充“热烈 / 昂扬”、10 首补充“神圣 / 仪式”（3 首重叠），校正另外 4 首明显误标。包括移除 Creep 的甜蜜、欢快、放松，保留思念和悲伤并补充孤独。类别没有合并，热血励志与活力仍独立。

每条规则都有歌曲 ID、增删标签和理由，不按艺人或标题批量套用，也不改写网易云缓存。编辑器仍以 ★ 表示原始识别，以高亮表示实际生效；“人工校正”说明的悬浮提示可查看理由。恢复自动标签会回到包含共享校正的默认结果。

这是一轮基于已知作品与录音元数据的人工审阅，未进行整库逐曲试听或音频分析。[完整改动及待审清单](MusicAtlasData/mood-curation-review.md) 保留判断依据；有争议的曲目暂不应用。发布包还包含最新 53 首个人修正的快照，仍只在新设备没有个人配置时导入。

## 从源码构建

使用带六个固定子模块的源码目录。普通 Git 检出可运行 `git submodule update --init --recursive`。已通过增量包还原的独立目录自带子模块文件。工具链为 Windows x64、MSBuild、UWP 构建工具、.NET Native 2.2、Windows SDK 10.0.26100.0、C# 13 和 Node.js。构建脚本执行地图生成、还原和 Release 构建，输出未签名 MSIX 到 `Artifacts`。应用签名材料独立保存。

```powershell
.\Build-MusicAtlas.ps1 -Version 2.1.38.6046
```

## 回归验证

Windows 原生测试使用 .NET 8，链接实际项目中的队列、存储、会话、搜索和音源代码。使用隔离测试目录和合成音频。WebView2 检查的参数为含 index.html、classifications.json 和 genres.json 的地图目录，可从新 MSIX 的 Assets/MusicAtlas 中取出。布局测试见 [LayoutTests](MusicAtlasBuild/LayoutTests/README.md)。

```powershell
dotnet run -c Release --project MusicAtlasBuild/NativeTests -- --player
dotnet run -c Release --project MusicAtlasBuild/NativeTests -- --natural-lifetime
dotnet run -c Release --project MusicAtlasBuild/NativeTests -- --continuity=5400
dotnet run -c Release --project MusicAtlasBuild/BridgeTests -- "D:\HyPlayerCheck\Assets\MusicAtlas"
pwsh -File MusicAtlasBuild/LayoutTests/Run.ps1
Set-Location MusicAtlasBuild
npm install --ignore-scripts --no-package-lock
npx playwright install chromium
npm test
node test-host.cjs
node verify-hyplayer-ui.cjs
```

长测由真实 Windows MediaPlayer 的结束事件推进，不接管系统媒体键。快速换源诊断在全部自然样本记录完成后才主动回收，支持判断旧源能否释放。计数与静音连播仅覆盖测试宿主。仍需检查完整安装、升级、账户授权、系统媒体键、最小化后台、蓝牙、音质、跨设备及恢复行为。

## Android

Android 在独立的 `android/p0` 工作目录实现，当前为 `0.2.1-preview`。两端共用组合筛选语义、公开分类和 schema 4 迁移格式。手机端使用 Compose 和 Media3。真实设备及账号验收进度见 Android 工程的 `DevelopDoc/Android`。

## GitHub fork / 上游贡献说明

发布 ZIP、源代码 ZIP 和 SHA256 清单适合上传到自己的 fork 的 GitHub Release。先创建 fork，再基于上述旧版 commit 创建分支，复制本版本的改动文件；不要上传 `Artifacts`、私人备份、账户缓存或证书私钥。

音乐地图的主要修改位于 `Pages/MusicAtlas*`、`Assets/MusicAtlas`、歌单按钮、两处播放菜单及 `MusicAtlasBuild`。清单版本提升和本地发布签名是分发事项；向上游提交时应单独审查。上游当前主分支的结构与此旧版本不同，不能把此包描述为已兼容主分支或已被上游接受。

保留原项目 `LICENCE` 和第三方许可。提供二进制时同时提供对应的完整修改源码。本版本未改变歌曲版权或会员播放权限。
