package app.homekeeper

import android.util.JsonReader
import android.util.JsonToken
import java.io.File
import java.io.IOException

internal class Pairing private constructor(val url: String, val key: String) {
    companion object {
        private val address = Regex("http://([0-9]{1,3}(?:[.][0-9]{1,3}){3}):48732")
        private val secret = Regex("[0-9A-Fa-f]{64}")

        fun parse(text: String): Pairing? {
            if (text.length > 1024) return null
            return try {
                JsonReader(text.reader()).use { reader ->
                    var version = false
                    var url: String? = null
                    var key: String? = null
                    reader.beginObject()
                    while (reader.hasNext()) {
                        when (reader.nextName()) {
                            "version" -> {
                                if (version || reader.peek() != JsonToken.NUMBER ||
                                    reader.nextString() != "1") return null
                                version = true
                            }
                            "url" -> {
                                if (url != null || reader.peek() != JsonToken.STRING) return null
                                url = reader.nextString()
                            }
                            "key" -> {
                                if (key != null || reader.peek() != JsonToken.STRING) return null
                                key = reader.nextString()
                            }
                            else -> return null
                        }
                    }
                    reader.endObject()
                    if (!version || reader.peek() != JsonToken.END_DOCUMENT ||
                        url == null || key == null || !secret.matches(key)) return null
                    val ip = address.matchEntire(url)?.groupValues?.get(1) ?: return null
                    val parts = ip.split('.').map {
                        if (it.length > 1 && it.startsWith('0')) return null
                        it.toInt()
                    }
                    if (parts.any { it > 255 }) return null
                    val privateNetwork = parts[0] == 10 ||
                        (parts[0] == 172 && parts[1] in 16..31) ||
                        (parts[0] == 192 && parts[1] == 168)
                    if (privateNetwork) Pairing(url, key) else null
                }
            } catch (_: IOException) {
                null
            } catch (_: IllegalStateException) {
                null
            }
        }
    }
}

internal class PairingStore(private val directory: File) {
    private val file = File(directory, "pairing.json")

    fun read(): Pairing? {
        if (!file.exists()) return null
        if (file.length() > 4096) throw IOException()
        return Pairing.parse(file.readText()) ?: throw IOException()
    }

    fun save(text: String): Pairing? {
        val pairing = Pairing.parse(text) ?: return null
        read() // Не заменяем повреждённую или неизвестную версию.
        val temp = File.createTempFile("pairing", ".tmp", directory)
        try {
            temp.outputStream().use {
                it.write(text.toByteArray())
                it.fd.sync()
            }
            if (!temp.renameTo(file)) throw IOException()
            return pairing
        } finally {
            temp.delete()
        }
    }
}
