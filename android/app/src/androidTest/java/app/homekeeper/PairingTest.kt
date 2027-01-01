package app.homekeeper

import androidx.test.platform.app.InstrumentationRegistry
import org.junit.Assert.*
import org.junit.Test
import java.io.File
import java.io.IOException
import java.nio.file.Files
import java.security.SecureRandom

class PairingTest {
    private val key = ByteArray(32).also { SecureRandom().nextBytes(it) }
        .joinToString("") { "%02X".format(it) }
    private val url = "http://192.168.1.12:48732"
    private val code = """{"version":1,"url":"$url","key":"$key"}"""

    private fun temporaryStore(test: (File) -> Unit) {
        val cache = InstrumentationRegistry.getInstrumentation().targetContext.cacheDir
        val directory = Files.createTempDirectory(cache.toPath(), "pairing-test").toFile()
        try {
            test(directory)
        } finally {
            directory.deleteRecursively()
        }
    }

    @Test fun reopenAndChangeAddress() = temporaryStore { dir ->
        PairingStore(dir).save(code)
        assertEquals(url, PairingStore(dir).read()?.url)
        val next = "http://172.31.0.4:48732"
        PairingStore(dir).save(code.replace(url, next))
        val saved = PairingStore(dir).read()
        assertEquals(next, saved?.url)
        assertTrue(saved?.key == key)
    }

    @Test fun rejectInvalidCodesWithoutChangingSettings() = temporaryStore { dir ->
        val store = PairingStore(dir)
        store.save(code)
        val invalid = listOf(
            "", "HomeKeeper", code.dropLast(1), code + "{}", code.replace(":1,", ":2,"),
            code.replace(":1,", ":\"1\","), code.replace(key, key.dropLast(1)),
            code.replace(key, "Z".repeat(64)), code.replaceFirst("{", """{"version":1,""")
        ) + listOf("127.0.0.1", "172.32.0.1", "10.0.0.256", "192.168.01.1",
            "10.1.1.1@example.org").map { code.replace("192.168.1.12", it) } +
            listOf("$url/", "$url?key=x", url.replace("48732", "80")).map { code.replace(url, it) }
        for (input in invalid) {
            assertNull(store.save(input))
            assertTrue(File(dir, "pairing.json").readText() == code)
        }
    }

    @Test fun writeFailurePreservesPreviousPairing() = temporaryStore { dir ->
        val store = PairingStore(dir)
        store.save(code)
        val next = code.replace("192.168", "10.1")
        assertTrue(dir.setWritable(false, false))
        try {
            try {
                store.save(next)
                fail("Ожидался отказ записи")
            } catch (_: IOException) {
                assertEquals(url, PairingStore(dir).read()?.url)
            }
        } finally {
            assertTrue(dir.setWritable(true, true))
        }
        store.save(next)
        assertTrue(PairingStore(dir).read()?.key == key)
    }
}
