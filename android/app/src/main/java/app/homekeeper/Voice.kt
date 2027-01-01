package app.homekeeper

import android.Manifest
import android.app.Application
import android.content.Intent
import android.net.Uri
import android.provider.Settings
import android.media.MediaPlayer
import android.media.MediaRecorder
import android.os.Build
import android.os.SystemClock
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.delay
import java.io.File

internal class Voice(private val app: Application, private val store: CameraPhotos) {
    private val temp = File(app.filesDir, "recording.tmp")
    private var recorder by mutableStateOf<MediaRecorder?>(null)
    private var player by mutableStateOf<MediaPlayer?>(null)
    val recording get() = recorder != null
    val playing get() = player != null
    var present by mutableStateOf(store.voice.isFile)
        private set
    var message by mutableStateOf<String?>(null)
    private var started = 0L

    init { temp.delete() }

    fun refresh() {
        present = store.voice.isFile
        message = null
    }

    fun amplitude() = runCatching { recorder?.maxAmplitude ?: 0 }.getOrDefault(0)

    fun elapsed() = (SystemClock.elapsedRealtime() - started) / 1000


    @Suppress("DEPRECATION")
    fun record() {
        if (playing || recording) return
        message = null
        try {
            val available = PACKAGE_BYTES - store.photos().sumOf { it.length() }
            check(available > 0)
            val mic = if (Build.VERSION.SDK_INT >= 31) MediaRecorder(app) else MediaRecorder()
            recorder = mic
            mic.apply {
                setAudioSource(MediaRecorder.AudioSource.MIC)
                setOutputFormat(MediaRecorder.OutputFormat.MPEG_4)
                setAudioEncoder(MediaRecorder.AudioEncoder.AAC)
                setOutputFile(temp.absolutePath)
                setMaxFileSize(available)
                setOnErrorListener { source, _, _ ->
                    if (source === recorder) discard()
                }
                setOnInfoListener { source, code, _ ->
                    if (source === recorder && code == MediaRecorder.MEDIA_RECORDER_INFO_MAX_FILESIZE_REACHED) {
                        stop()
                        if (message == null) message = "Запись остановлена по размеру пакета."
                    }
                }
                prepare()
                start()
            }
            started = SystemClock.elapsedRealtime()
        } catch (_: Exception) {
            discard()
        }
    }

    private fun discard() {
        recorder?.release()
        recorder = null
        temp.delete()
        message = "Запись не сохранена. Проверьте микрофон, свободное место и лимит пакета 100 МиБ."
    }

    fun stop() {
        player?.release()
        player = null
        val mic = recorder ?: return
        try {
            mic.stop()
            mic.release()
            recorder = null
            val checkPlayer = MediaPlayer()
            try {
                checkPlayer.setDataSource(temp.absolutePath)
                checkPlayer.prepare()
                check(checkPlayer.duration > 0)
            } finally {
                checkPlayer.release()
            }
            store.publishVoice(temp)
            present = true
        } catch (_: Exception) {
            discard()
        }
    }

    fun play() {
        if (recording || playing) return
        message = null
        try {
            val audio = MediaPlayer()
            player = audio
            audio.setOnCompletionListener { if (it === player) stop() }
            audio.setOnErrorListener { source, _, _ ->
                if (source === player) playbackFailed()
                true
            }
            audio.setDataSource(store.voice.absolutePath)
            audio.prepare()
            audio.start()
            started = SystemClock.elapsedRealtime()
        } catch (_: Exception) {
            playbackFailed()
        }
    }

    private fun playbackFailed() {
        stop()
        message = "Не удалось воспроизвести запись."
    }

    fun remove() {
        if (recording || playing) return
        if (store.voice.delete()) {
            present = false
            message = null
        } else message = "Не удалось удалить запись."
    }
}

@Composable
internal fun VoiceControls(model: CameraModel) {
    val voice = model.voice
    val context = LocalContext.current
    var denied by rememberSaveable { mutableStateOf(false) }
    DisposableEffect(voice) { onDispose { voice.stop() } }
    val permission = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) {
        denied = !it
        if (it) voice.record()
        else voice.message = "Нет доступа к микрофону. Можно продолжить только с фотографиями."
    }
    Card(Modifier.fillMaxWidth()) {
        Column(Modifier.padding(12.dp)) {
            if (voice.recording || voice.playing) {
                var seconds by remember { mutableLongStateOf(voice.elapsed()) }
                var levels by remember { mutableStateOf(emptyList<Int>()) }
                LaunchedEffect(voice) {
                    while (true) {
                        seconds = voice.elapsed()
                        if (voice.recording) levels = (levels + voice.amplitude()).takeLast(40)
                        delay(125)
                    }
                }
                val mode = if (voice.recording) "Запись" else "Воспроизведение"
                Text("$mode %02d:%02d".format(seconds / 60, seconds % 60))
                if (voice.recording) {
                    val color = MaterialTheme.colorScheme.primary
                    androidx.compose.foundation.Canvas(Modifier.fillMaxWidth().height(36.dp)) {
                        val step = size.width / 40
                        levels.forEachIndexed { index, level ->
                            val x = step * (index + 0.5f)
                            val h = maxOf(1f, center.y * level / 32768f)
                            drawLine(color, androidx.compose.ui.geometry.Offset(x, center.y - h),
                                androidx.compose.ui.geometry.Offset(x, center.y + h), step / 2)
                        }
                    }
                }
                Button(onClick = voice::stop) { Text("Остановить") }
            } else {
                if (voice.present) {
                    Button(enabled = !model.busy, onClick = voice::play) { Text("Прослушать") }
                    TextButton(enabled = !model.busy, onClick = voice::remove) { Text("Удалить запись") }
                }
                OutlinedButton(enabled = !model.busy, onClick = {
                    permission.launch(Manifest.permission.RECORD_AUDIO)
                }) { Text(if (voice.present) "Перезаписать" else "Записать голос") }
            }
            voice.message?.let { Text(it) }
            if (denied) {
                TextButton(onClick = {
                    context.startActivity(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS,
                        Uri.fromParts("package", context.packageName, null)))
                }) { Text("Настройки приложения") }
            }
        }
    }
}

