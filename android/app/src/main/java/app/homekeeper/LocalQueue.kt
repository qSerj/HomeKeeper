package app.homekeeper

import android.media.MediaExtractor
import android.media.MediaFormat
import android.system.Os
import android.system.OsConstants
import java.io.File
import java.io.IOException
import java.io.RandomAccessFile
import java.nio.file.Files
import java.nio.file.StandardCopyOption.ATOMIC_MOVE
import java.security.MessageDigest
import java.time.OffsetDateTime
import java.time.format.DateTimeFormatter
import java.util.Locale
import java.util.UUID

internal class QueueProblem(message: String) : IOException(message)

internal fun ByteArray.sha256() = MessageDigest.getInstance("SHA-256").digest(this).hex()

private fun ByteArray.hex() = joinToString("") { "%02x".format(Locale.ROOT, it) }

internal val Pairing.destination get() = key.lowercase(Locale.ROOT).toByteArray().sha256()

private val timestamp = DateTimeFormatter.ofPattern("uuuu-MM-dd'T'HH:mm:ssxxx", Locale.ROOT)

private fun File.smallText(): String {
    if (!isFile || length() !in 1L..16384L) throw IOException()
    return readText()
}

private fun File.saveText(value: String) {
    val temp = File(parentFile, "$name.tmp")
    temp.outputStream().use {
        it.write(value.toByteArray())
        it.fd.sync()
    }
    if (temp.smallText() != value) throw IOException()
    Files.move(temp.toPath(), toPath(), ATOMIC_MOVE)
}

internal fun File.beginCapture() {
    mkdirs()
    val previous = File(this, "manifest.json")
    if (previous.exists() && !previous.smallText().startsWith("""{"version":1,"uuid":"""))
        throw QueueProblem("Неизвестный формат манифеста.")
    File(this, "started").saveText(OffsetDateTime.now().format(timestamp))
    // После удаления всех материалов начинается другая съёмка.
    for (name in listOf("manifest.json", "seal", "destination-v1")) {
        val old = File(this, name)
        if (old.exists() && !old.delete()) throw IOException()
    }
}

private fun File.syncDirectory() {
    try {
        val fd = Os.open(path, OsConstants.O_RDONLY or OsConstants.O_NONBLOCK, 0)
        try {
            if (!OsConstants.S_ISDIR(Os.fstat(fd).st_mode)) throw IOException()
            Os.fsync(fd)
        } finally { Os.close(fd) }
    } catch (e: android.system.ErrnoException) {
        throw IOException(e)
    }
}

internal data class QueuedPackage(
    val directory: File, val destination: String, val manifest: ByteArray, val files: List<File>
) {
    val uuid get() = directory.name
    val fingerprint get() = manifest.sha256()
}

internal class LocalQueue(private val root: File) {
    private val draft = File(root, "draft")
    private val queue = File(root, "queue")
    private val delivered = File(root, "delivered-v1")

    fun copies(): List<File> {
        if (!delivered.exists()) return emptyList()
        return (delivered.listFiles() ?: throw IOException()).filter {
            it.isDirectory && Regex("[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}").matches(it.name)
        }
    }

    fun markDelivered(packet: QueuedPackage) = synchronized(LocalQueue::class.java) {
        val target = File(delivered, packet.uuid)
        if (packet.directory.parentFile != queue || target.exists()) throw IOException()
        delivered.mkdirs()
        root.syncDirectory()
        Files.move(packet.directory.toPath(), target.toPath(), ATOMIC_MOVE)
        delivered.syncDirectory()
        queue.syncDirectory()
    }

    fun clearCopies(selected: List<File>) = synchronized(LocalQueue::class.java) {
        val allowed = copies()
        delivered.syncDirectory()
        queue.syncDirectory()
        for (folder in selected) {
            if (folder !in allowed || !folder.deleteRecursively()) throw IOException()
        }
        delivered.syncDirectory()
    }

    fun pending(): List<File> {
        if (!queue.exists()) return emptyList()
        return (queue.listFiles() ?: throw IOException()).sortedBy { it.lastModified() }
    }

    private fun identity(folder: File): Pair<String, String> {
        val fields = File(folder, "destination-v1").smallText().split(" ")
        if (fields.size != 2 || !Regex("[0-9a-f]{64}").matches(fields[1]) ||
            !Regex("[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}").matches(fields[0]))
            throw QueueProblem("Повреждены сведения о пакете.")
        return fields[0] to fields[1]
    }

    fun enqueue(destination: String): File = synchronized(LocalQueue::class.java) {
        if (!draft.isDirectory || CameraPhotos.orderedPhotos(draft).isEmpty()) throw QueueProblem("Добавьте фото.")
        val marker = File(draft, "destination-v1")
        if (!marker.exists()) marker.saveText("${UUID.randomUUID()} $destination")
        val (uuid, bound) = identity(draft)
        if (destination != bound) throw QueueProblem("Для повтора подключитесь к прежнему складу.")
        val target = File(queue, uuid)
        if (target.exists()) throw QueueProblem("Пакет с таким номером уже существует.")
        val started = File(draft, "started")
        if (!started.exists()) started.saveText(OffsetDateTime.now().format(timestamp))
        val manifest = File(draft, "manifest.json")
        if (manifest.exists() && !manifest.smallText().startsWith("""{"version":1,"uuid":"$uuid","""))
            throw QueueProblem("Неизвестный формат манифеста.")
        val json = describe(draft, uuid, true).first
        manifest.saveText(json)
        File(draft, "seal").saveText((bound + json).toByteArray().sha256())
        queue.mkdirs()
        draft.syncDirectory()
        root.syncDirectory()
        Files.move(draft.toPath(), target.toPath(), ATOMIC_MOVE)
        // После публикации нельзя предлагать повторную постановку.
        try {
            queue.syncDirectory()
            root.syncDirectory()
        } catch (e: IOException) {
            throw QueueProblem("Пакет в очереди. Не удалось подтвердить синхронизацию диска.")
        }
        target
    }

    fun destinationOf(folder: File): String {
        val (uuid, destination) = identity(folder)
        if (uuid != folder.name) throw IOException()
        return destination
    }

    fun verify(folder: File): QueuedPackage {
        val (uuid, bound) = identity(folder)
        if (uuid != folder.name) throw IOException()
        val (json, files) = describe(folder, uuid, false)
        val bytes = File(folder, "manifest.json").smallText().toByteArray()
        if (!bytes.contentEquals(json.toByteArray()) ||
            File(folder, "seal").smallText() != (bound + json).toByteArray().sha256()) throw IOException()
        return QueuedPackage(folder, bound, bytes, files)
    }

    private fun describe(folder: File, uuid: String, sync: Boolean): Pair<String, List<File>> {
        val time = File(folder, "started").smallText()
        try {
            if (OffsetDateTime.parse(time, timestamp).format(timestamp) != time) throw IOException()
        } catch (e: java.time.DateTimeException) { throw IOException(e) }
        val photos = CameraPhotos.orderedPhotos(folder)
        if (photos.size !in 1..PHOTO_LIMIT) throw QueueProblem("Нужно от 1 до 10 фото.")
        val voice = File(folder, "voice.m4a")
        val files = if (voice.exists()) photos + voice else photos
        if (files.any { !it.isFile || it.length() !in 1L..PACKAGE_BYTES } ||
            files.sumOf { it.length() } > PACKAGE_BYTES) throw QueueProblem("Проверьте файлы и лимит 100 МиБ.")
        val parts = files.mapIndexed { index, file ->
            val role = if (file == voice) "voice" else "photo"
            if (file == voice) validateVoice(file) else CameraPhotos.validatePhoto(file)
            val digest = MessageDigest.getInstance("SHA-256")
            RandomAccessFile(file, if (sync) "rw" else "r").use {
                if (sync) it.fd.sync()
                val buffer = ByteArray(65536)
                while (true) {
                    val count = it.read(buffer)
                    if (count < 0) break
                    digest.update(buffer, 0, count)
                }
                if (it.filePointer != file.length()) throw IOException()
            }
            """{"number":${index + 1},"role":"$role","size":${file.length()},"sha256":"${digest.digest().hex()}"}"""
        }
        return """{"version":1,"uuid":"$uuid","capturedAt":"$time","parts":[${parts.joinToString(",")}]}""" to files
    }

    private fun validateVoice(file: File) {
        val extractor = MediaExtractor()
        try {
            extractor.setDataSource(file.path)
            if (extractor.trackCount != 1 ||
                extractor.getTrackFormat(0).getString(MediaFormat.KEY_MIME) != MediaFormat.MIMETYPE_AUDIO_AAC)
                throw QueueProblem("Перезапишите голосовое описание.")
            extractor.selectTrack(0)
            if (extractor.sampleTime < 0) throw QueueProblem("В записи нет звука.")
        } catch (e: RuntimeException) {
            throw IOException(e)
        } finally { extractor.release() }
    }
}
