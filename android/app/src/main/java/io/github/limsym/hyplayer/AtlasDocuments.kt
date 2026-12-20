package io.github.limsym.hyplayer

import android.app.Application
import android.net.Uri
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import io.github.limsym.hyplayer.atlas.*
import java.time.LocalDate
import kotlinx.coroutines.*
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.flow.receiveAsFlow

class AtlasDocuments(private val app: Application, private val scope: CoroutineScope) {
    private val store = ClassificationStore.get(app)
    private val requests = Channel<Transfer>(Channel.CONFLATED)
    val actions = requests.receiveAsFlow()
    val revisions = store.changes
    var viewport: AtlasViewport? = null
    var mapReset by mutableIntStateOf(0)
        private set
    var pendingMap by mutableStateOf(false)
    var pendingEditor by mutableStateOf(false)
    var leaveAction by mutableStateOf<(() -> Unit)?>(null)
    var preview by mutableStateOf<ImportPreview?>(null)
        private set
    var busy by mutableStateOf(false)
        private set
    var summary by mutableStateOf<String?>(null)

    fun guard(editor: Boolean = false, action: () -> Unit) {
        if (if (editor) pendingEditor else pendingMap) {
            leaveAction = {
                if (editor) pendingEditor = false else {
                    pendingMap = false
                    mapReset++
                }
                action()
            }
        } else action()
    }

    fun showCount() {
        if (revisions.value == null) perform { store.read().notice?.let { summary = it } }
    }

    fun request(transfer: Transfer) {
        if (pendingMap || pendingEditor) { summary = "请先完成地图分类的保存"; return }
        if (busy || preview != null) return
        if (transfer == Transfer.RESTORE) perform { preview = store.backupPreview() }
        else requests.trySend(transfer)
    }

    fun read(uri: Uri?) {
        if (uri == null) return
        perform {
            val incoming = withContext(Dispatchers.IO) {
                require(uri.scheme == "content")
                requireNotNull(app.contentResolver.openInputStream(uri)).use { Classification.read(it, importing = true) }
            }
            preview = store.preview(incoming)
        }
    }

    fun write(uri: Uri?) {
        if (uri == null) return
        perform {
            val document = store.read().value
            withContext(Dispatchers.IO) {
                require(uri.scheme == "content")
                requireNotNull(app.contentResolver.openOutputStream(uri, "wt")).use {
                    it.write(document.text.toByteArray())
                    it.flush()
                }
            }
            summary = "已导出 ${document.songs} 首人工分类，含 ${document.clears} 个手动清空的维度。文件不含账号、歌单和音频地址。"
        }
    }

    fun cancel() { if (!busy) preview = null }

    fun apply(replace: Boolean) {
        val action = preview ?: return
        perform {
            try {
                summary = when (val result = store.apply(action, replace)) {
                    is CommitResult.Saved -> "分类已更新，共 ${result.state.value.songs} 首。可从操作前的备份恢复。"
                    is CommitResult.Conflict -> "本机分类已变化，未覆盖。请重新选择文件并预览。"
                }
            } finally { preview = null }
        }
    }

    private fun perform(action: suspend () -> Unit) {
        if (busy) return
        scope.launch {
            busy = true
            try { action() }
            catch (error: CancellationException) { throw error }
            catch (error: InvalidClassification) { summary = error.message }
            catch (_: Exception) { summary = "文件操作未完成，原有分类仍保留。请检查文件内容、可用空间和读写权限。" }
            finally { busy = false }
        }
    }

    fun resetView() {
        mapReset++
        viewport = null
        pendingMap = false
        pendingEditor = false
        leaveAction = null
    }
}

@Composable
fun ClassificationDialogs(documents: AtlasDocuments) {
    val input = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument(), documents::read)
    val output = rememberLauncherForActivityResult(ActivityResultContracts.CreateDocument("application/json"), documents::write)
    LaunchedEffect(documents) {
        documents.actions.collect { action ->
            try {
                when (action) {
                    Transfer.IMPORT -> input.launch(arrayOf("application/json", "text/json", "text/plain", "application/octet-stream"))
                    Transfer.EXPORT -> output.launch("HyPlayer-分类-${LocalDate.now()}.json")
                    Transfer.RESTORE -> Unit
                }
            } catch (_: android.content.ActivityNotFoundException) { documents.summary = "设备上没有可用的系统文件选择器" }
        }
    }
    documents.leaveAction?.let { leave ->
        AlertDialog(onDismissRequest = { documents.leaveAction = null },
            title = { Text("还有修改未确认保存") },
            text = { Text("离开后未保存的分类可能丢失。可以留在此页检查保存结果或重试。") },
            confirmButton = { TextButton(onClick = { documents.leaveAction = null }) { Text("继续编辑") } },
            dismissButton = { TextButton(onClick = { documents.leaveAction = null; leave() }) { Text("仍然离开") } })
    }
    documents.preview?.let { preview ->
        var confirm by remember(preview) { mutableStateOf(false) }
        AlertDialog(onDismissRequest = documents::cancel,
            title = { Text(when {
                confirm -> "替换全部分类与主页设置？"
                preview.restoring -> "恢复分类备份"
                else -> "导入分类预览"
            }) },
            text = {
                Column(Modifier.verticalScroll(rememberScrollState())) {
                    if (confirm) {
                        Text("只保留文件中的内容，文件中没有的本机修改也会被移除。替换前会保存本机备份。")
                    } else {
                        Text("本机 ${preview.current.value.songs} 首，文件 ${preview.incoming.songs} 首。文件含 ${preview.incoming.clears} 个手动清空的维度。")
                        Spacer(Modifier.height(12.dp))
                        Text("合并会补入 ${preview.merged.added} 项新分类，保留本机 ${preview.merged.conflicts} 项冲突值及主页设置。")
                        Spacer(Modifier.height(12.dp))
                        Subtle("写入前会自动备份。保留的分类可在安卓和 Windows 间交换。")
                        TextButton(enabled = !documents.busy, onClick = { confirm = true }) { Text("全部替换…", color = tones.error) }
                    }
                    if (documents.busy) LinearProgressIndicator()
                }
            },
            confirmButton = { Button(enabled = !documents.busy && (confirm || preview.merged.added > 0),
                onClick = { documents.apply(confirm) }) { Text(if (confirm) "确认替换" else "合并分类") } },
            dismissButton = { TextButton(enabled = !documents.busy, onClick = {
                if (confirm) confirm = false else documents.cancel()
            }) { Text(if (confirm) "返回预览" else "取消") } })
    }
    documents.summary?.let { notice ->
        AlertDialog(onDismissRequest = { documents.summary = null }, title = { Text("音乐地图分类") },
            text = { Text(notice) }, confirmButton = {
                TextButton(onClick = { documents.summary = null }) { Text("知道了") }
            })
    }
}
