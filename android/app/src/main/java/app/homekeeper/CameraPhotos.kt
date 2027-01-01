package app.homekeeper

import android.Manifest
import android.app.Application
import android.content.ActivityNotFoundException
import android.content.Intent
import android.graphics.BitmapFactory
import android.media.ExifInterface
import android.net.Uri
import android.provider.Settings
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.activity.result.PickVisualMediaRequest
import androidx.compose.ui.Alignment
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.foundation.Image
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.rotate
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import androidx.core.content.FileProvider
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import kotlinx.coroutines.*
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import java.io.File
import java.io.IOException
import java.io.InputStream
import java.nio.file.Files

class CaptureProvider : FileProvider()

internal const val PHOTO_LIMIT = 10
internal const val PACKAGE_BYTES = 100L * 1024 * 1024
private class InvalidPhoto(val reason: String) : IOException(reason)

internal class CameraPhotos(root: File) {
    private val capture = File(root, "capture")
    private val draft = File(root, "draft")

    val voice = File(draft, "voice.m4a")

    @Synchronized
    fun publishVoice(source: File) {
        if (source.length() == 0L || source.length() + photos().sumOf { it.length() } > PACKAGE_BYTES)
            throw IOException("Проверьте размер записи.")
        if (!voice.exists() && photos().isEmpty()) draft.beginCapture()
        draft.mkdirs()
        Files.move(source.toPath(), voice.toPath(), java.nio.file.StandardCopyOption.ATOMIC_MOVE)
    }

    fun photos(): List<File> = orderedPhotos(draft)

    fun remove(file: File): List<File> {
        val current = photos()
        if (file !in current || !file.delete()) throw IOException("Не удалось убрать фото.")
        return current - file
    }

    fun addFromGallery(open: () -> InputStream?): List<File> {
        val current = photos()
        if (current.size >= PHOTO_LIMIT) throw InvalidPhoto("В пакете уже 10 фото.")
        var remaining = PACKAGE_BYTES - voice.length() - current.sumOf { it.length() }
        val temp = prepare()
        try {
            val input = open() ?: throw IOException()
            input.use {
                temp.outputStream().use { output ->
                    val buffer = ByteArray(65536)
                    while (true) {
                        val count = input.read(buffer)
                        if (count < 0) break
                        remaining -= count
                        if (remaining < 0) throw InvalidPhoto("Размер пакета превысит 100 МиБ.")
                        output.write(buffer, 0, count)
                    }
                }
            }
            return finish(temp.name, true)
        } finally {
            temp.delete()
        }
    }

    fun prepare(): File {
        capture.mkdirs()
        return File.createTempFile("photo", ".jpg", capture)
    }

    @Synchronized
    fun finish(name: String, accepted: Boolean): List<File> {
        require(name == File(name).name && name.startsWith("photo") && name.endsWith(".jpg"))
        val source = File(capture, name)
        try {
            val current = photos()
            if (!accepted) return current
            if (current.size >= PHOTO_LIMIT ||
                current.sumOf { it.length() } + voice.length() + source.length() > PACKAGE_BYTES)
                throw InvalidPhoto("Превышен предел пакета в 10 фото или 100 МиБ.")
            validatePhoto(source)
            if (current.isEmpty() && !voice.exists()) draft.beginCapture()
            draft.mkdirs()
            val next = (current.lastOrNull()?.nameWithoutExtension?.toLong() ?: 0L) + 1
            val target = File(draft, next.toString().padStart(2, '0') + ".jpg")
            Files.move(source.toPath(), target.toPath())
            return current + target
        } finally {
            source.delete()
        }
    }

    companion object {
        fun orderedPhotos(draft: File): List<File> {
            if (!draft.exists()) return emptyList()
            return (draft.listFiles() ?: throw IOException())
                .filter { it.isFile && it.extension == "jpg" }
                .sortedBy { it.nameWithoutExtension.toLongOrNull() ?: throw IOException() }
        }

        fun validatePhoto(source: File) {
            val info = dimensions(source)
            if (info.outMimeType != "image/jpeg" || info.outWidth !in 1..16384 ||
                info.outHeight !in 1..16384 || info.outWidth.toLong() * info.outHeight > 64000000 ||
                !hasEndMarker(source) || preview(source, 256) == null)
                throw InvalidPhoto("Нужен целый JPEG до 64 Мп, не более 16 384 пикселей по каждой стороне.")
        }

        private fun hasEndMarker(file: File) = java.io.RandomAccessFile(file, "r").use {
            if (it.length() < 2) return@use false
            it.seek(it.length() - 2)
            it.readUnsignedShort() == 0xffd9
        }
    }
}

private fun dimensions(file: File) = BitmapFactory.Options().apply {
    inJustDecodeBounds = true
    BitmapFactory.decodeFile(file.path, this)
}

private fun preview(file: File, edge: Int): android.graphics.Bitmap? {
    val options = dimensions(file)
    options.inJustDecodeBounds = false
    options.inSampleSize = 1
    while (maxOf(options.outWidth, options.outHeight) / options.inSampleSize > edge)
        options.inSampleSize *= 2
    return BitmapFactory.decodeFile(file.path, options)
}

class CameraModel(app: Application) : AndroidViewModel(app) {
    private val store = CameraPhotos(app.filesDir)
    internal val voice = Voice(app, store)

    override fun onCleared() { voice.stop() }

    private val operations = Mutex()
    var photos by mutableStateOf<List<File>>(emptyList())
        private set
    var busy by mutableStateOf(false)
        private set
    var error by mutableStateOf<String?>(null)

    internal val queue = LocalQueue(app.filesDir)
    var waiting by mutableStateOf<Int?>(null)
        private set
    var transmitting by mutableStateOf(false)
        private set
    private var manual = false
    var copies by mutableStateOf<List<File>>(emptyList())
        private set
    var deliveryMessage by mutableStateOf<String?>(null)
        private set
    var requestNetwork by mutableStateOf(false)
        private set

    fun retryNow() {
        manual = true
        requestNetwork = true
    }

    fun networkResult(granted: Boolean) {
        requestNetwork = false
        val trigger = if (manual) Trigger.MANUAL else Trigger.AUTO
        manual = false
        if (!granted) {
            deliveryMessage = "Для передачи разрешите доступ к локальной сети в настройках."
            return
        }
        scheduleDelivery(getApplication<Application>(), trigger)
    }

    init {
        viewModelScope.launch {
            deliveryProgress.collect {
                transmitting = it.sending != null
                deliveryMessage = it.message.takeIf { text -> text.isNotEmpty() }
                reloadCounts()
            }
        }
    }
    private suspend fun reloadCounts() {
        waiting = try { withContext(Dispatchers.IO) { queue.pending().size } }
            catch (_: IOException) { null }
        copies = try { withContext(Dispatchers.IO) { queue.copies() } }
            catch (_: IOException) { deliveryMessage = "Не удалось прочитать доставленные копии."; emptyList() }
    }

    fun clean(selected: List<File>) {
        viewModelScope.launch {
            try {
                withContext(Dispatchers.IO) { queue.clearCopies(selected) }
            } catch (_: IOException) {
                deliveryMessage = "Очистка не завершена. Повторите её."
            }
            reloadCounts()
        }
    }

    var saving by mutableStateOf(false)
        private set
    var retry by mutableStateOf(false)
        private set

    init { update { store.photos() } }

    fun send() {
        if (busy || photos.isEmpty() || voice.recording) return
        voice.stop()
        saving = true
        busy = true
        error = null
        viewModelScope.launch {
            operations.withLock {
                try {
                    withContext(Dispatchers.IO) {
                        val pairing = PairingStore(getApplication<Application>().noBackupFilesDir).read()
                            ?: throw QueueProblem("Подключитесь к компьютеру.")
                        queue.enqueue(pairing.destination)
                    }
                    requestNetwork = true
                } catch (e: IOException) {
                    error = (e as? QueueProblem)?.message ?: (e as? InvalidPhoto)?.reason
                        ?: "Не удалось сохранить пакет. Проверьте свободное место и повторите."
                } finally {
                    try {
                        photos = withContext(Dispatchers.IO) { store.photos() }
                        voice.refresh()
                        retry = error != null && photos.isNotEmpty()
                        waiting = withContext(Dispatchers.IO) { queue.pending().size }
                    } catch (_: IOException) {
                        waiting = null
                        error = "Не удалось перечитать папки. Проверьте свободное место."
                    }
                    saving = false
                    busy = false
                }
            }
        }
    }

    fun finish(name: String, accepted: Boolean) = update { store.finish(name, accepted) }

    fun remove(file: File) = update { store.remove(file) }

    fun importPhotos(uris: List<Uri>) {
        if (uris.isEmpty()) return
        val resolver = getApplication<Application>().contentResolver
        update {
            val failures = mutableListOf<String>()
            var current = store.photos()
            for ((index, uri) in uris.withIndex()) {
                try {
                    if (uri.scheme != "content") throw IOException()
                    current = store.addFromGallery { resolver.openInputStream(uri) }
                } catch (e: Exception) {
                    val reason = when (e) {
                        is InvalidPhoto -> e.reason
                        is IOException, is SecurityException, is IllegalArgumentException ->
                            "Проверьте доступ к файлу и свободное место."
                        else -> throw e
                    }
                    failures.add("Фото №${index + 1} из галереи не добавлено. $reason")
                }
            }
            if (failures.isNotEmpty()) throw InvalidPhoto(failures.joinToString("\n"))
            current
        }
    }

    private fun update(action: () -> List<File>) {
        viewModelScope.launch {
            operations.withLock {
                busy = true
                retry = false
                error = null
                try {
                    photos = withContext(Dispatchers.IO) { action() }
                } catch (e: IOException) {
                    error = (e as? InvalidPhoto)?.reason
                        ?: "Не удалось изменить подборку. Проверьте свободное место."
                    try {
                        photos = withContext(Dispatchers.IO) { store.photos() }
                    } catch (_: IOException) {
                        error = "Не удалось прочитать подборку."
                    }
                } finally {
                    busy = false
                }
            }
        }
    }
}

@Composable
fun PacketPhotos(model: CameraModel) {
    val context = LocalContext.current
    var pending by rememberSaveable { mutableStateOf<String?>(null) }
    var denied by rememberSaveable { mutableStateOf(false) }
    val camera = rememberLauncherForActivityResult(ActivityResultContracts.TakePicture()) { ok ->
        pending?.let { model.finish(it, ok) }
        pending = null
    }
    val permission = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
        denied = !granted
        if (granted && pending == null) {
            try {
                val file = CameraPhotos(context.filesDir).prepare()
                pending = file.name
                camera.launch(FileProvider.getUriForFile(context, context.packageName + ".capture", file))
            } catch (e: Exception) {
                pending?.let { File(context.filesDir, "capture/$it").delete() }
                pending = null
                model.error = when (e) {
                    is ActivityNotFoundException, is SecurityException -> "Камера недоступна."
                    is IOException -> "Не удалось создать файл. Проверьте свободное место."
                    else -> throw e
                }
            }
        }
    }
    val photos = model.photos
    val gallery = rememberLauncherForActivityResult(
        ActivityResultContracts.PickMultipleVisualMedia(PHOTO_LIMIT), model::importPhotos
    )
    val single = rememberLauncherForActivityResult(ActivityResultContracts.PickVisualMedia()) {
        it?.let { uri -> model.importPhotos(listOf(uri)) }
    }
    val enabled = !model.busy && !model.voice.recording && pending == null
    Text("Фотографии · ${photos.size} из $PHOTO_LIMIT", style = MaterialTheme.typography.titleMedium)
    Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
        if (photos.isNotEmpty()) LazyRow(Modifier.weight(1f), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            itemsIndexed(photos, key = { _, file -> file.name }) { index, file ->
                Thumbnail(file, index + 1, enabled) { model.remove(file) }
            }
        }
        if (photos.size < PHOTO_LIMIT) OutlinedButton(
            enabled = !model.busy && !model.voice.recording && pending == null,
            onClick = {
                model.error = null
                permission.launch(Manifest.permission.CAMERA)
            },
            modifier = Modifier.size(112.dp), shape = MaterialTheme.shapes.large,
            contentPadding = PaddingValues(4.dp)
        ) { Text("＋\nДобавить фото", textAlign = androidx.compose.ui.text.style.TextAlign.Center) }
    }
    if (photos.size < PHOTO_LIMIT) OutlinedButton(enabled = enabled, onClick = {
        model.error = null
        val remaining = PHOTO_LIMIT - photos.size
        val request = PickVisualMediaRequest.Builder()
            .setMediaType(ActivityResultContracts.PickVisualMedia.ImageOnly)
            .setOrderedSelection(true)
        try {
            if (remaining == 1) single.launch(request.build())
            else gallery.launch(request.setMaxItems(remaining).build())
        } catch (_: ActivityNotFoundException) {
            model.error = "Выбор фото недоступен."
        } catch (_: SecurityException) {
            model.error = "Нет доступа к выбору фото."
        }
    }) { Text("Из галереи") }
    model.error?.let { Text(it, color = MaterialTheme.colorScheme.error) }
    if (denied) {
        Text("Для съёмки разрешите доступ к камере. Добавленные фото сохранены.")
        TextButton(onClick = {
            context.startActivity(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS,
                Uri.fromParts("package", context.packageName, null)))
        }) { Text("Настройки приложения") }
    }
}

@Composable
private fun Thumbnail(file: File, number: Int, enabled: Boolean, remove: () -> Unit) {
    val photo by produceState<Pair<android.graphics.Bitmap, Float>?>(null, file) {
        value = withContext(Dispatchers.IO) {
            val angle = try {
                when (ExifInterface(file.path).getAttributeInt(ExifInterface.TAG_ORIENTATION, 1)) {
                    6 -> 90f
                    3 -> 180f
                    8 -> 270f
                    else -> 0f
                }
            } catch (_: IOException) { 0f }
            preview(file, 512)?.let { it to angle }
        }
    }
    Box(Modifier.size(112.dp).clip(MaterialTheme.shapes.large)) {
        photo?.let { (bitmap, angle) ->
            Image(bitmap.asImageBitmap(), "Фото $number", Modifier.fillMaxSize().rotate(angle),
                contentScale = ContentScale.Crop)
        } ?: Text("Фото $number")
        FilledIconButton(
            onClick = remove, enabled = enabled,
            modifier = Modifier.align(Alignment.TopEnd).semantics {
                contentDescription = "Убрать фото $number из пакета"
            }
        ) { Text("×", style = MaterialTheme.typography.titleLarge) }
    }
}
