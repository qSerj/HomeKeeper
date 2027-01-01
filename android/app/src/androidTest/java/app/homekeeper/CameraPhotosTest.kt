package app.homekeeper

import android.graphics.Bitmap
import android.graphics.Color
import androidx.test.platform.app.InstrumentationRegistry
import org.junit.Assert.*
import org.junit.Test
import java.io.File
import java.io.ByteArrayOutputStream
import java.net.HttpURLConnection
import java.net.URL
import java.io.IOException
import java.nio.file.Files

class CameraPhotosTest {
    private class Receiver(url: URL, val status: Int, val json: String) : HttpURLConnection(url) {
        val request = ByteArrayOutputStream()
        override fun connect() {}
        override fun disconnect() {}
        override fun usingProxy() = false
        override fun getOutputStream() = request
        override fun getResponseCode() = status
        override fun getContentType() = "application/json; charset=utf-8"
        override fun getContentLengthLong() = json.toByteArray().size.toLong()
        override fun getInputStream() = json.byteInputStream()
        fun declaredLength() = fixedContentLengthLong
    }

    @Test fun onlyMatchingReceiptAllowsManualCleanup() = temporaryDraft { root ->
        val store = CameraPhotos(root)
        val original = shot(store, Color.RED)
        val bytes = original.readBytes()
        store.addFromGallery { original.inputStream() }
        val pairing = Pairing.parse("""{"version":1,"url":"http://192.168.1.2:48732","key":"${"a".repeat(64)}"}""")!!
        val queue = LocalQueue(root)
        val folder = queue.enqueue(pairing.destination)
        val packet = queue.verify(folder)
        val ok = """{"uuid":"${packet.uuid}","result":"received","fingerprint":"${packet.fingerprint}"}"""
        fun attempt(status: Int, json: String) {
            postPackage(pairing, queue.verify(folder)) { Receiver(it, status, json) }
            queue.markDelivered(packet)
        }
        for (bad in listOf("{}", ok.dropLast(1), ok + "{}", ok.replace("received", "pending"),
            ok.replace(packet.uuid, java.util.UUID.randomUUID().toString()),
            ok.replace(packet.fingerprint, "0".repeat(64)), ok.replace("{", """{"result":"received","""),
            ok.replace("{", """{"extra":null,"""))) {
            expectFailure { attempt(201, bad) }
        }
        for (code in listOf(202, 302, 401, 409, 503)) expectFailure { attempt(code, ok) }
        assertArrayEquals(bytes, LocalQueue(root).verify(folder).files.single().readBytes())
        val obstacle = File(root, "delivered-v1").apply { writeText("занято") }
        expectFailure { attempt(201, ok) }
        assertEquals(listOf(folder), LocalQueue(root).pending())
        assertTrue(obstacle.delete())
        attempt(200, ok)
        val reopened = LocalQueue(root)
        assertTrue(reopened.pending().isEmpty())
        val selected = reopened.copies()
        assertArrayEquals(bytes, reopened.verify(selected.single()).files.single().readBytes())
        store.addFromGallery { original.inputStream() }
        val waiting = reopened.enqueue(pairing.destination)
        reopened.clearCopies(selected)
        assertTrue(LocalQueue(root).copies().isEmpty())
        assertArrayEquals(bytes, reopened.verify(waiting).files.single().readBytes())
        assertArrayEquals(bytes, original.readBytes())
    }

    @Test fun requestPreservesBytesWithAndWithoutVoice() = temporaryDraft { root ->
        val pairing = Pairing.parse("""{"version":1,"url":"http://10.0.0.1:48732","key":"${"b".repeat(64)}"}""")!!
        val photo = File(root, "1.jpg").apply { writeBytes(byteArrayOf(-1, 0, 13, 10)) }
        val voice = File(root, "voice.m4a").apply { writeBytes(byteArrayOf(2, 0, -2)) }
        for (files in listOf(listOf(photo), listOf(photo, voice))) {
            val packet = QueuedPackage(File(root, java.util.UUID.randomUUID().toString()),
                pairing.destination, "{  }".toByteArray(), files)
            lateinit var pc: Receiver
            postPackage(pairing, packet) {
                pc = Receiver(it, 201, """{"result":"received","uuid":"${packet.uuid}","fingerprint":"${packet.fingerprint}"}""")
                pc
            }
            assertEquals(pairing.url + "/v1/packages", pc.url.toString())
            assertEquals("POST", pc.requestMethod)
            assertFalse(pc.instanceFollowRedirects)
            assertTrue(pc.getRequestProperty("Authorization") == "Bearer ${pairing.key}")
            assertEquals(pc.declaredLength(), pc.request.size().toLong())
            val boundary = pc.getRequestProperty("Content-Type").substringAfter("boundary=")
            val expected = ByteArrayOutputStream()
            fun part(name: String, type: String, bytes: ByteArray) {
                expected.write("--$boundary\r\nContent-Disposition: form-data; name=\"$name\"\r\nContent-Type: $type\r\n\r\n".toByteArray())
                expected.write(bytes)
                expected.write("\r\n".toByteArray())
            }
            part("manifest", "application/json", packet.manifest)
            part("file1", "image/jpeg", photo.readBytes())
            if (voice in files) part("file2", "audio/mp4", voice.readBytes())
            expected.write("--$boundary--\r\n".toByteArray())
            assertArrayEquals(expected.toByteArray(), pc.request.toByteArray())
        }
    }

    private fun connection(host: Int, key: String = "a") =
        Pairing.parse("""{"version":1,"url":"http://192.168.1.$host:48732","key":"${key.repeat(64)}"}""")!!

    private fun pendingPhoto(root: File, pairing: Pairing): File {
        val camera = CameraPhotos(root)
        val source = shot(camera, Color.RED)
        camera.addFromGallery { source.inputStream() }
        return LocalQueue(root).enqueue(pairing.destination)
    }

    private fun withRetries(test: (File, android.content.SharedPreferences) -> Unit) =
        temporaryDraft { root ->
            val context = InstrumentationRegistry.getInstrumentation().targetContext
            try {
                test(root, context.getSharedPreferences(root.name, 0))
            } finally {
                context.deleteSharedPreferences(root.name)
            }
        }

    @Test fun lostResponseRestartBackoffAndManualRetry() = withRetries { root, state ->
        val pairing = connection(2)
        val folder = pendingPhoto(root, pairing)
        val first = LocalQueue(root).verify(folder)
        val bytes = first.files.single().readBytes()
        var time = 1000L
        var attempts = 0
        fun restart() = Resend(LocalQueue(root), state, { time }) { _, packet ->
            assertEquals(first.uuid, packet.uuid)
            assertArrayEquals(first.manifest, packet.manifest)
            assertArrayEquals(bytes, packet.files.single().readBytes())
            when (++attempts) {
                1 -> throw IOException()
                2 -> throw DeliveryProblem(429, "Занят")
                in 3..7 -> throw DeliveryProblem(503, "Сбой")
                else -> checkReceipt(packet, 200, "application/json",
                    """{"uuid":"${packet.uuid}","result":"received","fingerprint":"${packet.fingerprint}"}""".toByteArray())
            }
        }
        for (seconds in listOf(10, 20, 40, 80, 160, 300, 300)) {
            val result = restart().run(pairing, Trigger.AUTO)
            assertEquals(time + seconds * 1000L, result.next!!)
            val before = attempts
            restart().run(pairing, Trigger.AUTO)
            assertEquals(before, attempts)
            time = requireNotNull(result.next)
        }
        time -= 1000
        restart().run(pairing, Trigger.MANUAL)
        restart().run(pairing, Trigger.AUTO)
        assertEquals(8, attempts)
        assertTrue(LocalQueue(root).pending().isEmpty())
        assertEquals(first.uuid, LocalQueue(root).copies().single().name)
    }

    @Test fun authorizationRequiresMatchingQrAndOtherWarehouseCanProgress() = withRetries { root, state ->
        val original = connection(2)
        val other = connection(3, "b")
        val first = pendingPhoto(root, original)
        var calls = 0
        fun restart() = Resend(LocalQueue(root), state) { pairing, packet ->
            assertEquals(pairing.destination, packet.destination)
            if (++calls == 1) throw DeliveryProblem(401, "Ключ")
            if (packet.uuid == first.name) assertEquals(connection(4).url, pairing.url)
        }
        restart().run(original, Trigger.AUTO)
        restart().run(original, Trigger.MANUAL)
        assertEquals(1, calls)
        pendingPhoto(root, other)
        restart().run(other, Trigger.QR)
        assertEquals(listOf(first), LocalQueue(root).pending())
        restart().run(connection(4), Trigger.QR)
        assertEquals(3, calls)
        assertEquals(2, LocalQueue(root).copies().size)
    }

    @Test fun permanentFailureAndCorruptionDoNotBlockNextPacket() = withRetries { root, state ->
        val pairing = connection(2)
        val blocked = pendingPhoto(root, pairing)
        val broken = pendingPhoto(root, pairing)
        val file = LocalQueue(root).verify(broken).files.single()
        file.appendBytes(byteArrayOf(1))
        val damaged = file.readBytes()
        pendingPhoto(root, pairing)
        var calls = 0
        var status = 409
        fun restart() = Resend(LocalQueue(root), state) { _, packet ->
            calls++
            assertNotEquals(broken.name, packet.uuid)
            if (packet.uuid == blocked.name) throw DeliveryProblem(status, "Стоп")
        }
        assertNull(restart().run(pairing, Trigger.AUTO).next)
        assertEquals(2, calls)
        for (code in listOf(400, 413, 415, 422, 500, 507, 201)) {
            status = code
            val before = calls
            restart().run(pairing, Trigger.MANUAL)
            restart().run(pairing, Trigger.AUTO)
            restart().run(pairing, Trigger.QR)
            assertEquals(before + 1, calls)
        }
        assertArrayEquals(damaged, file.readBytes())
        assertEquals(setOf(blocked, broken), LocalQueue(root).pending().toSet())
    }

    private fun temporaryDraft(test: (File) -> Unit) {
        val cache = InstrumentationRegistry.getInstrumentation().targetContext.cacheDir
        val root = Files.createTempDirectory(cache.toPath(), "camera-test").toFile()
        try {
            test(root)
        } finally {
            root.deleteRecursively()
        }
    }

    @Test fun voiceReplacementPreservesPhotosAndRejectsOversize() = temporaryDraft { root ->
        val store = CameraPhotos(root)
        val photo = store.finish(shot(store, Color.RED).name, true).single()
        val original = photo.readBytes()
        val tmp = File(root, "recording.tmp")
        for (value in listOf("first", "second")) {
            tmp.writeText(value)
            store.publishVoice(tmp)
            assertEquals(value, CameraPhotos(root).voice.readText())
        }
        java.io.RandomAccessFile(tmp, "rw").use { it.setLength(PACKAGE_BYTES) }
        try {
            store.publishVoice(tmp)
            fail("Превышен общий размер")
        } catch (_: IOException) {
            assertEquals("second", CameraPhotos(root).voice.readText())
            assertArrayEquals(original, photo.readBytes())
        }
    }

    @Test fun failedVoiceMoveCanBeRetried() = temporaryDraft { root ->
        val store = CameraPhotos(root)
        val photo = store.finish(shot(store, Color.BLUE).name, true).single()
        val original = photo.readBytes()
        val tmp = File(root, "recording.tmp").apply { writeText("test") }
        assertTrue(store.voice.mkdir())
        try {
            store.publishVoice(tmp)
            fail("Каталог мешает записи файла")
        } catch (_: IOException) {
            assertEquals("test", tmp.readText())
            assertTrue(store.voice.delete())
        }
        store.publishVoice(tmp)
        val reopened = CameraPhotos(root)
        assertEquals("test", reopened.voice.readText())
        assertArrayEquals(original, reopened.photos().single().readBytes())
    }

    private fun shot(store: CameraPhotos, color: Int): File {
        val bitmap = Bitmap.createBitmap(1600, 1200, Bitmap.Config.ARGB_8888)
        bitmap.eraseColor(color)
        val file = store.prepare()
        file.outputStream().use { assertTrue(bitmap.compress(Bitmap.CompressFormat.JPEG, 95, it)) }
        bitmap.recycle()
        return file
    }

    @Test fun galleryCopiesKeepOrderAndLeaveOriginalsIntact() = temporaryDraft { root ->
        val store = CameraPhotos(root)
        val camera = store.finish(shot(store, Color.RED).name, true).single()
        val red = camera.readBytes()
        val first = shot(store, Color.BLUE)
        val second = shot(store, Color.GREEN)
        val blue = first.readBytes()
        val green = second.readBytes()
        val copy = store.addFromGallery { first.inputStream() }.last()
        val mixed = store.addFromGallery { second.inputStream() }
        assertArrayEquals(blue, mixed[1].readBytes())
        assertArrayEquals(green, mixed[2].readBytes())
        store.remove(copy)
        val reopened = CameraPhotos(root).photos()
        assertEquals(2, reopened.size)
        assertArrayEquals(red, reopened[0].readBytes())
        assertArrayEquals(green, reopened[1].readBytes())
        store.finish(shot(store, Color.YELLOW).name, true)
        assertEquals(reopened, CameraPhotos(root).photos().take(2))
        store.remove(camera)
        assertEquals(2, CameraPhotos(root).photos().size)
        assertArrayEquals(blue, first.readBytes())
        assertArrayEquals(green, second.readBytes())
    }

    @Test fun fullDraftAcceptsAnotherPhotoAfterRemovalInNumericOrder() = temporaryDraft { root ->
        val store = CameraPhotos(root)
        val source = shot(store, Color.BLUE)
        val original = source.readBytes()
        val draft = File(root, "draft")
        assertTrue(draft.mkdir())
        val full = (90..99).map { source.copyTo(File(draft, "$it.jpg")) }
        try {
            store.addFromGallery { source.inputStream() }
            fail("Ожидался отказ при добавлении одиннадцатого фото")
        } catch (_: IOException) {
            assertEquals(full, CameraPhotos(root).photos())
        }

        store.remove(full[4])
        val replacement = shot(store, Color.GREEN)
        store.addFromGallery { replacement.inputStream() }
        val reopened = CameraPhotos(root).photos()
        assertEquals((full - full[4]) + File(draft, "100.jpg"), reopened)
        reopened.dropLast(1).forEach { assertArrayEquals(original, it.readBytes()) }
        assertArrayEquals(replacement.readBytes(), reopened.last().readBytes())
        assertArrayEquals(original, source.readBytes())
    }

    @Test fun galleryFailureDoesNotReplaceExistingPhotos() = temporaryDraft { root ->
        val store = CameraPhotos(root)
        val source = shot(store, Color.BLUE)
        val original = source.readBytes()
        val saved = store.addFromGallery { source.inputStream() }.single()
        val obstacle = File(saved.parentFile, "02.jpg")
        assertTrue(obstacle.mkdir())
        try {
            store.addFromGallery { source.inputStream() }
            fail("Ожидалась ошибка записи")
        } catch (_: IOException) {
            assertTrue(obstacle.delete())
        }
        try {
            store.addFromGallery { "текст".byteInputStream() }
            fail("Ожидался отказ для другого формата")
        } catch (_: IOException) {
            assertArrayEquals(original, CameraPhotos(root).photos().single().readBytes())
        }
        assertArrayEquals(original, source.readBytes())
        assertEquals(2, store.addFromGallery { source.inputStream() }.size)
    }

    @Test fun originalsSurviveCancellationAndReopening() = temporaryDraft { root ->
        val store = CameraPhotos(root)
        val first = shot(store, Color.RED)
        val red = first.readBytes()
        store.finish(first.name, true)
        val cancelled = shot(store, Color.GREEN)
        store.finish(cancelled.name, false)
        assertFalse(cancelled.exists())
        val second = shot(store, Color.BLUE)
        val blue = second.readBytes()
        CameraPhotos(root).finish(second.name, true)
        val saved = CameraPhotos(root).photos()
        assertEquals(2, saved.size)
        assertArrayEquals(red, saved[0].readBytes())
        assertArrayEquals(blue, saved[1].readBytes())
    }

    @Test fun failedWriteAndTruncatedJpegPreserveFirstPhoto() = temporaryDraft { root ->
        val store = CameraPhotos(root)
        val first = shot(store, Color.RED)
        val original = first.readBytes()
        val saved = store.finish(first.name, true).single()
        val obstacle = File(saved.parentFile, "02.jpg")
        assertTrue(obstacle.mkdir())
        try {
            store.finish(shot(store, Color.BLUE).name, true)
            fail("Ожидалась ошибка записи")
        } catch (_: IOException) {
            assertTrue(obstacle.isDirectory)
        }
        assertTrue(obstacle.delete())
        val partial = store.prepare()
        partial.writeBytes(original.copyOf(original.size / 2))
        try {
            store.finish(partial.name, true)
            fail("Ожидался отказ при неполном JPEG")
        } catch (_: IOException) {
            assertArrayEquals(original, CameraPhotos(root).photos().single().readBytes())
        }
        val retry = shot(store, Color.GREEN)
        assertEquals(2, store.finish(retry.name, true).size)
    }

    private fun expectFailure(action: () -> Unit) {
        try {
            action()
            fail("Ожидался отказ")
        } catch (_: IOException) { }
    }

    @Test fun queuedFilesSurviveSecondTapRestartAndNewCapture() = temporaryDraft { root ->
        val store = CameraPhotos(root)
        val first = shot(store, Color.RED)
        val red = first.readBytes()
        store.addFromGallery { first.inputStream() }
        val started = File(root, "draft/started").readText()
        val blue = store.finish(shot(store, Color.BLUE).name, true).last().readBytes()
        val queue = LocalQueue(root)
        val destination = "a".repeat(64)
        val folder = queue.enqueue(destination)
        expectFailure { queue.enqueue(destination) }
        assertTrue(store.photos().isEmpty())
        store.finish(shot(store, Color.GREEN).name, true)
        val reopened = LocalQueue(root)
        assertEquals(folder, reopened.pending().single())
        val saved = reopened.verify(folder)
        assertEquals(destination, saved.destination)
        assertEquals(4, java.util.UUID.fromString(saved.uuid).version())
        val json = org.json.JSONObject(String(saved.manifest, Charsets.UTF_8))
        assertEquals(started, json.getString("capturedAt"))
        assertEquals(saved.uuid, json.getString("uuid"))
        val parts = json.getJSONArray("parts")
        assertEquals(2, parts.length())
        assertEquals(red.sha256(), parts.getJSONObject(0).getString("sha256"))
        assertEquals(2, parts.getJSONObject(1).getInt("number"))
        assertArrayEquals(red, first.readBytes())
        assertArrayEquals(red, saved.files.first().readBytes())
        assertArrayEquals(blue, saved.files.last().readBytes())
        saved.files.first().writeBytes(blue)
        expectFailure { reopened.verify(folder) }
        assertTrue(folder.exists())
        assertArrayEquals(blue, saved.files.last().readBytes())
    }

    @Test fun failedPublicationKeepsDraftAndDestinationForRetry() = temporaryDraft { root ->
        val store = CameraPhotos(root)
        val original = store.finish(shot(store, Color.BLUE).name, true).single().readBytes()
        val obstacle = File(root, "queue").apply { writeText("занято") }
        val destination = "b".repeat(64)
        expectFailure { LocalQueue(root).enqueue(destination) }
        val manifest = File(root, "draft/manifest.json").readBytes()
        assertArrayEquals(original, CameraPhotos(root).photos().single().readBytes())
        assertTrue(obstacle.delete())
        val reopened = LocalQueue(root)
        expectFailure { reopened.enqueue("c".repeat(64)) }
        assertTrue(reopened.pending().isEmpty())
        val saved = reopened.verify(reopened.enqueue(destination))
        assertArrayEquals(manifest, saved.manifest)
        assertArrayEquals(original, saved.files.single().readBytes())
        assertEquals(1, reopened.pending().size)
    }

    @Test fun manifestWriteFailureAndInvalidVoiceKeepSources() = temporaryDraft { root ->
        val store = CameraPhotos(root)
        val photo = store.finish(shot(store, Color.RED).name, true).single()
        val original = photo.readBytes()
        val queue = LocalQueue(root)
        val obstacle = File(root, "draft/manifest.json.tmp")
        assertTrue(obstacle.mkdir())
        val destination = "d".repeat(64)
        expectFailure { queue.enqueue(destination) }
        assertTrue(obstacle.delete())
        store.voice.writeText("test")
        expectFailure { queue.enqueue(destination) }
        assertEquals("test", store.voice.readText())
        assertArrayEquals(original, photo.readBytes())
        assertTrue(queue.pending().isEmpty())
        assertTrue(store.voice.delete())
        assertArrayEquals(original, queue.verify(queue.enqueue(destination)).files.single().readBytes())
    }
}
