package app.homekeeper

import android.Manifest
import android.content.Context
import android.content.SharedPreferences
import android.content.pm.PackageManager
import android.os.Build
import androidx.work.*
import kotlinx.coroutines.flow.MutableStateFlow
import java.io.IOException
import java.util.concurrent.TimeUnit

internal enum class Trigger { AUTO, MANUAL, QR }

internal data class Progress(val message: String, val next: Long? = null, val sending: String? = null)

internal class Resend(
    private val queue: LocalQueue,
    private val state: SharedPreferences,
    private val now: () -> Long = System::currentTimeMillis,
    private val post: (Pairing, QueuedPackage) -> Unit = { pairing, packet -> postPackage(pairing, packet) }
) {
    fun run(pairing: Pairing, trigger: Trigger, active: () -> Boolean = { true },
            report: (Progress) -> Unit = {}): Progress {
        val reasons = linkedSetOf<String>()
        var next: Long? = null
        val auth = "auth-" + pairing.destination
        if (trigger == Trigger.QR) save(state.edit().remove(auth))
        val folders = queue.pending()
        if (folders.isEmpty()) return Progress("")
        for (folder in folders) {
            if (!active()) return Progress("Передача приостановлена.")
            val id = folder.name
            val label = "Пакет " + id.take(8) + ". "
            val destination = try { queue.destinationOf(folder) } catch (_: IOException) {
                reasons += label + "Не удалось проверить привязку пакета."
                continue
            }
            if (destination != pairing.destination) {
                reasons += "Для части очереди отсканируйте QR прежнего склада."
                continue
            }
            if (state.getBoolean(auth, false)) {
                reasons += "ПК отклонил ключ. Отсканируйте QR прежнего склада."
                continue
            }
            val due = state.getLong("due-$id", 0)
            val reason = state.getString("reason-$id", null)
            if (reason != null && trigger != Trigger.MANUAL) {
                if (due == 0L) {
                    reasons += label + reason
                    continue
                }
                if (trigger == Trigger.AUTO && due - now() in 1L..300000L) {
                    next = minOf(next ?: Long.MAX_VALUE, due)
                    reasons += label + reason
                    continue
                }
            }
            report(Progress("Передаём…", sending = id))
            val packet = try { queue.verify(folder) } catch (_: IOException) {
                reasons += label + "Не удалось проверить файлы пакета. Материалы сохранены."
                continue
            }
            if (!active()) return Progress("Передача приостановлена.")
            var temporary = false
            val failure = try {
                post(pairing, packet)
                null
            } catch (e: DeliveryProblem) {
                if (e.status == 401) {
                    save(state.edit().putBoolean(auth, true))
                    next = null
                    reasons += "ПК отклонил ключ. Отсканируйте QR прежнего склада."
                    continue
                }
                temporary = e.status == 429 || e.status in 501..599 && e.status != 507
                val message = e.message ?: "Проверьте ответ ПК."
                if (e.status in listOf(400, 413, 415, 422)) "$message Создайте исправленный пакет." else message
            } catch (_: IOException) {
                temporary = true
                "Нет связи с ПК или передача прервана."
            }
            val edit = state.edit().remove("reason-$id").remove("due-$id").remove("delay-$id")
            if (failure == null) {
                try { queue.markDelivered(packet) } catch (_: IOException) {
                    reasons += label + "Не удалось записать отметку доставки. Проверьте память телефона."
                }
            } else {
                reasons += label + failure
                edit.putString("reason-$id", failure)
                if (temporary) {
                    val delay = (state.getLong("delay-$id", 5000) * 2).coerceAtMost(300000)
                    val until = now() + delay
                    edit.putLong("delay-$id", delay).putLong("due-$id", until)
                    next = minOf(next ?: Long.MAX_VALUE, until)
                }
            }
            if (failure != null || reason != null) save(edit)
        }
        if (next != null) reasons += "Повторим автоматически."
        return Progress(reasons.joinToString(" ").ifEmpty { "Доставлено" }, next)
    }

    private fun save(edit: SharedPreferences.Editor) {
        if (!edit.commit()) throw IOException()
    }
}

internal val deliveryProgress = MutableStateFlow(Progress(""))

internal fun scheduleDelivery(context: Context, trigger: Trigger = Trigger.AUTO, due: Long? = null,
                              destination: String? = null) {
    val request = OneTimeWorkRequestBuilder<DeliveryWorker>()
        .setInputData(workDataOf("trigger" to trigger.name, "destination" to destination))
        .setInitialDelay(((due ?: 0L) - System.currentTimeMillis()).coerceAtLeast(0L), TimeUnit.MILLISECONDS)
        .build()
    val manager = WorkManager.getInstance(context)
    if (due == null) manager.enqueue(request)
    else manager.enqueueUniqueWork("delivery-$due", ExistingWorkPolicy.KEEP, request)
}

class DeliveryWorker(context: Context, params: WorkerParameters) : Worker(context, params) {
    override fun doWork(): Result = synchronized(DeliveryWorker::class.java) {
        val context = applicationContext
        val queue = LocalQueue(context.filesDir)
        try {
            if (isStopped) return Result.success()
            if (queue.pending().isEmpty()) {
                if (deliveryProgress.value.message != "Доставлено") deliveryProgress.value = Progress("")
                return Result.success()
            }
            if (Build.VERSION.SDK_INT >= 37 &&
                context.checkSelfPermission(Manifest.permission.ACCESS_LOCAL_NETWORK) != PackageManager.PERMISSION_GRANTED) {
                deliveryProgress.value = Progress("Разрешите доступ к локальной сети в настройках.")
                return Result.success()
            }
            val store = PairingStore(context.noBackupFilesDir)
            val pairing = store.read() ?: throw IOException()
            val trigger = if (runAttemptCount > 0 ||
                inputData.getString("destination")?.let { it != pairing.destination } == true) Trigger.AUTO
                else Trigger.valueOf(inputData.getString("trigger") ?: "AUTO")
            val resend = Resend(queue, context.getSharedPreferences("resend-v1", Context.MODE_PRIVATE))
            val progress = resend.run(pairing, trigger, active = {
                !isStopped && store.read()?.let { it.url == pairing.url && it.key == pairing.key } == true
            }, report = { deliveryProgress.value = it })
            deliveryProgress.value = progress
            progress.next?.let { scheduleDelivery(context, due = it) }
            Result.success()
        } catch (_: SecurityException) {
            deliveryProgress.value = Progress("Проверьте разрешение на доступ к локальной сети.")
            Result.success()
        } catch (_: IOException) {
            deliveryProgress.value = Progress("Проверьте подключение к складу и память телефона.")
            Result.success()
        }
    }
}
