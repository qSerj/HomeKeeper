package app.homekeeper

import android.util.JsonReader
import android.util.JsonToken
import java.io.IOException
import java.io.OutputStream
import java.net.HttpURLConnection
import java.net.Proxy
import java.net.URL
import java.security.SecureRandom

internal class Multipart(private val packet: QueuedPackage) {
    val boundary = "hk" + ByteArray(24).also { SecureRandom().nextBytes(it) }.sha256()

    private fun header(name: String, type: String) =
        "--$boundary\r\nContent-Disposition: form-data; name=\"$name\"\r\nContent-Type: $type\r\n\r\n".toByteArray()

    private val first = header("manifest", "application/json")
    private val headers = packet.files.mapIndexed { i, file ->
        header("file${i + 1}", if (file.name == "voice.m4a") "audio/mp4" else "image/jpeg")
    }
    private val newline = "\r\n".toByteArray()
    private val end = "--$boundary--\r\n".toByteArray()
    val length = packet.files.sumOf { it.length() } + first.size + packet.manifest.size +
        headers.sumOf { it.size } + newline.size * (headers.size + 1) + end.size

    fun writeTo(out: OutputStream) {
        out.write(first)
        out.write(packet.manifest)
        out.write(newline)
        packet.files.forEachIndexed { index, file ->
            out.write(headers[index])
            file.inputStream().use { it.copyTo(out, 65536) }
            out.write(newline)
        }
        out.write(end)
    }
}

internal class DeliveryProblem(val status: Int, message: String) : IOException(message)

internal fun checkReceipt(packet: QueuedPackage, status: Int, type: String?, bytes: ByteArray) {
    if (status != 200 && status != 201) throw DeliveryProblem(status, when (status) {
        401 -> "Проверьте подключение к прежнему складу."
        400 -> "ПК отклонил формат пакета."
        409 -> "Конфликт номера пакета. Сверьте материалы на ПК."
        413 -> "Превышен лимит пакета."
        415 -> "ПК не поддерживает формат файла."
        422 -> "ПК не смог проверить файл."
        429 -> "Приёмник занят."
        500 -> "Проверьте квитанцию на ПК."
        507 -> "На ПК недостаточно места."
        else -> "ПК не подтвердил приём (HTTP $status)."
    })
    val invalid = DeliveryProblem(status, "Ошибка подтверждения. Пакет остаётся в очереди.")
    if (!Regex("""application/json(\s*;\s*charset\s*=\s*(utf-8|"utf-8"))?""",
            RegexOption.IGNORE_CASE).matches(type?.trim().orEmpty())) throw invalid
    val expected = mutableMapOf("result" to "received", "uuid" to packet.uuid,
        "fingerprint" to packet.fingerprint)
    try {
        val json = bytes.decodeToString(throwOnInvalidSequence = true)
        if (json.startsWith('\uFEFF')) throw invalid
        JsonReader(json.reader()).use {
            it.beginObject()
            while (it.hasNext()) {
                val value = expected.remove(it.nextName()) ?: throw invalid
                if (it.peek() != JsonToken.STRING || it.nextString() != value) throw invalid
            }
            it.endObject()
            if (expected.isNotEmpty() || it.peek() != JsonToken.END_DOCUMENT) throw invalid
        }
    } catch (_: IOException) { throw invalid }
      catch (_: IllegalStateException) { throw invalid }
      catch (_: IllegalArgumentException) { throw invalid }
}

internal fun postPackage(pairing: Pairing, packet: QueuedPackage,
    open: (URL) -> HttpURLConnection = { it.openConnection(Proxy.NO_PROXY) as HttpURLConnection }
) {
    if (pairing.destination != packet.destination) throw QueueProblem("Нужен прежний склад.")
    val body = Multipart(packet)
    val connection = open(URL(pairing.url + "/v1/packages"))
    try {
        connection.apply {
            instanceFollowRedirects = false
            connectTimeout = 10000
            readTimeout = 30000
            useCaches = false
            requestMethod = "POST"
            doOutput = true
            setRequestProperty("Authorization", "Bearer ${pairing.key}")
            setRequestProperty("Content-Type", "multipart/form-data; boundary=${body.boundary}")
            setRequestProperty("Accept-Encoding", "identity")
            setFixedLengthStreamingMode(body.length)
            outputStream.buffered().use(body::writeTo)
        }
        val status = connection.responseCode
        val bytes = ByteArray(4097)
        var size = 0
        if (status == 200 || status == 201) {
            connection.inputStream.use {
                while (size < bytes.size) {
                    val count = it.read(bytes, size, bytes.size - size)
                    if (count < 0) break
                    size += count
                }
            }
            if (size == bytes.size || (connection.contentLengthLong >= 0 &&
                    connection.contentLengthLong != size.toLong())) {
                throw DeliveryProblem(status, "Ошибка длины подтверждения.")
            }
        }
        checkReceipt(packet, status, connection.contentType, bytes.copyOf(size))
    } finally { connection.disconnect() }
}
