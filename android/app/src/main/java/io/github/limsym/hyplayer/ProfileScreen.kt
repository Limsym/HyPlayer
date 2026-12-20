package io.github.limsym.hyplayer

import android.os.Build
import android.system.Os
import android.system.OsConstants
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalWindowInfo
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.webkit.WebViewCompat
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import io.github.limsym.hyplayer.atlas.Transfer
import io.github.limsym.hyplayer.data.Appearance
import io.github.limsym.hyplayer.data.Preferences

internal fun qualityName(value: String) = when (value) {
    "standard" -> "标准"
    "higher" -> "较高"
    "exhigh" -> "极高"
    "lossless" -> "无损"
    "hires" -> "Hi-Res"
    else -> "平台默认"
}

private fun themeName(value: Appearance) = when (value) {
    Appearance.SYSTEM -> "跟随系统"
    Appearance.LIGHT -> "浅色"
    Appearance.DARK -> "深色"
}

private enum class Setting { THEME, QUALITY, DIAGNOSTICS, LOGOUT, HISTORY, CACHE }

@Composable
internal fun SettingsGroup(content: @Composable ColumnScope.() -> Unit) {
    Column(Modifier.fillMaxWidth().padding(horizontal = 18.dp).clip(RoundedCornerShape(20.dp))
        .background(tones.surfaceContainerLowest), content = content)
}

@Composable
fun ProfileScreen(model: PlayerModel, prefs: Preferences, local: () -> Unit, enterIds: () -> Unit) {
    var setting by rememberSaveable { mutableStateOf<Setting?>(null) }
    val account = model.session.account
    val classification by model.documents.revisions.collectAsStateWithLifecycle()
    LaunchedEffect(model) { model.documents.showCount() }
    Column(Modifier.fillMaxSize()) {
        TitleBar("我的")
        Column(Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(bottom = 28.dp)) {
            SettingsGroup {
                if (account == null) Login(model)
                else Row(Modifier.padding(18.dp), verticalAlignment = Alignment.CenterVertically) {
                    Artwork(account.nickname, null, Modifier.size(50.dp), 25.dp)
                    Spacer(Modifier.width(14.dp))
                    Column(Modifier.weight(1f)) {
                        Text(account.nickname, fontWeight = FontWeight.SemiBold, fontSize = 18.sp)
                        Subtle("网易云音乐")
                    }
                    TextButton(enabled = !model.authBusy, onClick = { setting = Setting.LOGOUT }) { Text("退出登录") }
                }
                model.authError?.let {
                    NoticeRow(it, "重新检查") { if (!model.authBusy) model.restoreAccount() }
                }
            }
            SectionTitle("播放")
            SettingsGroup {
                SettingRow(Mark.Folder, "选择本地音频", onClick = local)
                SettingRow(Mark.List, "按歌曲 ID 播放", onClick = enterIds)
                SettingRow(Mark.Equalizer, "在线音质", qualityName(prefs.quality)) { setting = Setting.QUALITY }
                SettingRow(Mark.Tune, "外观", themeName(prefs.appearance)) { setting = Setting.THEME }
            }
            SectionTitle("音乐地图")
            SettingsGroup {
                SettingRow(Mark.Map, "导出分类", classification?.let { "${it.value.songs} 首人工修正" }.orEmpty()) {
                    model.documents.request(Transfer.EXPORT)
                }
                SettingRow(Mark.Folder, "导入分类", "JSON · 先预览") { model.documents.request(Transfer.IMPORT) }
                SettingRow(Mark.Reload, "恢复分类备份") { model.documents.request(Transfer.RESTORE) }
                if (model.documents.busy) LinearProgressIndicator(Modifier.fillMaxWidth())
            }
            SectionTitle("数据与隐私")
            SettingsGroup {
                SettingRow(Mark.Clock, "清空最近播放") { setting = Setting.HISTORY }
                SettingRow(Mark.Reload, "清理元数据缓存") { setting = Setting.CACHE }
                SettingRow(Mark.Info, "设备与版本") { setting = Setting.DIAGNOSTICS }
            }
            Subtle("登录凭据由系统密钥库保护。音乐地图不会接收账号、密码或播放地址。",
                Modifier.padding(horizontal = 24.dp, vertical = 14.dp))
        }
    }
    val close = { setting = null }
    when (setting) {
        Setting.THEME -> Options("外观", Appearance.entries.toList(), prefs.appearance, ::themeName, close) {
            model.theme(it)
        }
        Setting.QUALITY -> Options("在线音质", listOf("standard", "higher", "exhigh", "lossless"), prefs.quality,
            ::qualityName, close, "实际音质取决于账号权限和平台提供的音源。") { model.quality(it) }
        Setting.DIAGNOSTICS -> Diagnostics(close)
        Setting.LOGOUT -> Confirm("退出登录", "将清除本机会话并停止在线队列。本地音频和个人分类会保留。", close, model::logout)
        Setting.HISTORY -> Confirm("清空最近播放", "清空当前账号在此设备上的播放记录。", close, model::clearHistory)
        Setting.CACHE -> Confirm("清理元数据缓存", "移除当前账号的歌单、曲目详情、歌词和共用标签缓存。保留登录与个人分类。", close, model::clearCache)
        null -> Unit
    }
}

@Composable
private fun Login(model: PlayerModel) {
    var phone by remember { mutableStateOf("") }
    var country by remember { mutableStateOf("86") }
    var password by remember { mutableStateOf("") }
    Column(Modifier.padding(18.dp), verticalArrangement = Arrangement.spacedBy(11.dp)) {
        Text("登录网易云音乐", fontSize = 19.sp, fontWeight = FontWeight.SemiBold)
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            OutlinedTextField(country, { country = it.filter { c -> c in '0'..'9' }.take(4) },
                Modifier.width(88.dp), label = { Text("区号") }, prefix = { Text("+") }, singleLine = true,
                keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Phone), shape = RoundedCornerShape(14.dp))
            OutlinedTextField(phone, { phone = it.filter { c -> c in '0'..'9' }.take(20) },
                Modifier.weight(1f), label = { Text("手机号") }, singleLine = true,
                keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Phone), shape = RoundedCornerShape(14.dp))
        }
        OutlinedTextField(password, { password = it }, Modifier.fillMaxWidth(), label = { Text("密码") },
            singleLine = true, keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Password),
            visualTransformation = PasswordVisualTransformation(), shape = RoundedCornerShape(14.dp))
        Button(onClick = { model.login(phone, country, password); password = "" },
            enabled = !model.authBusy && country.isNotEmpty() && phone.length >= 5 && password.isNotEmpty(),
            modifier = Modifier.fillMaxWidth().heightIn(min = 47.dp)) {
            Text(if (model.authBusy) "正在检查账号" else "登录")
        }
        Subtle("只向网易云音乐提交。本应用不会保存密码。")
    }
}

@Composable
internal fun Confirm(title: String, detail: String, close: () -> Unit, action: () -> Unit) {
    AlertDialog(onDismissRequest = close, title = { Text(title) }, text = { Text(detail) },
        confirmButton = { TextButton(onClick = { close(); action() }) { Text("确认") } },
        dismissButton = { TextButton(onClick = close) { Text("取消") } })
}

@Composable
private fun <T> Options(title: String, items: List<T>, selected: T, name: (T) -> String, close: () -> Unit,
                        info: String? = null, choose: (T) -> Unit) {
    AlertDialog(onDismissRequest = close, title = { Text(title) },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState())) {
                items.forEach { value ->
                    Row(Modifier.fillMaxWidth().clickable { choose(value); close() }.padding(vertical = 13.dp),
                        verticalAlignment = Alignment.CenterVertically) {
                        Text(name(value), Modifier.weight(1f), color = if (value == selected) tones.primary else tones.onSurface)
                        if (value == selected) Symbol(Mark.Check, 20.dp, tones.primary)
                    }
                }
                info?.let { Subtle(it, Modifier.padding(top = 8.dp)) }
            }
        }, confirmButton = { TextButton(onClick = close) { Text("取消") } })
}

@Composable
private fun Diagnostics(close: () -> Unit) {
    val context = LocalContext.current
    val window = LocalWindowInfo.current.containerSize
    val density = LocalDensity.current
    val width = with(density) { window.width.toDp().value.toInt() }
    val height = with(density) { window.height.toDp().value.toInt() }
    val version = remember { context.packageManager.getPackageInfo(context.packageName, 0).versionName }
    val webview = remember { WebViewCompat.getCurrentWebViewPackage(context)?.versionName ?: "未检测到" }
    val pageSize = remember { runCatching { Os.sysconf(OsConstants._SC_PAGESIZE).toString() }.getOrDefault("未知") }
    val details = "HyPlayer $version\n${Build.MODEL} · Android ${Build.VERSION.RELEASE} · API ${Build.VERSION.SDK_INT}\n" +
        "构建 ${Build.DISPLAY}\nWebView $webview\n${Build.SUPPORTED_ABIS.joinToString()} · 页大小 $pageSize B\n" +
        "窗口 $width × $height dp"
    AlertDialog(onDismissRequest = close, title = { Text("设备与版本") },
        text = { Text(details, Modifier.verticalScroll(rememberScrollState()), lineHeight = 24.sp, fontSize = 14.sp) },
        confirmButton = { TextButton(onClick = close) { Text("完成") } })
}
