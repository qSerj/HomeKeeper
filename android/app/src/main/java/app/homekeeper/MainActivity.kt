package app.homekeeper

import android.Manifest
import android.app.Application
import android.content.Intent
import android.net.Uri
import android.os.Bundle
import android.provider.Settings
import androidx.activity.ComponentActivity
import androidx.activity.compose.*
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.activity.viewModels
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import kotlinx.coroutines.*
import java.io.IOException

class PairingModel(app: Application) : AndroidViewModel(app) {
    var address by mutableStateOf<String?>(null)
        private set
    var busy by mutableStateOf(false)
        private set
    var error by mutableStateOf<String?>(null)

    init { load() }

    fun load(code: String? = null) {
        if (busy) return
        busy = true
        error = null
        viewModelScope.launch {
            try {
                val saved = withContext(Dispatchers.IO) {
                    val store = PairingStore(getApplication<Application>().noBackupFilesDir)
                    if (code == null) store.read() else store.save(code)
                }
                if (code != null && saved == null) {
                    error = "Неверный QR-код. Покажите код из окна приёма HomeKeeper."
                } else {
                    address = saved?.url
                    if (code != null && saved != null) {
                        scheduleDelivery(getApplication<Application>(), Trigger.QR, destination = saved.destination)
                    }
                }
            } catch (_: IOException) {
                error = if (code == null) "Не удалось прочитать подключение."
                        else "Не удалось сохранить подключение. Проверьте свободное место."
            } finally {
                busy = false
            }
        }
    }
}

class MainActivity : ComponentActivity() {
    private val model by viewModels<PairingModel>()
    private val cameraModel by viewModels<CameraModel>()

    override fun onResume() {
        super.onResume()
        scheduleDelivery(this)
    }

    override fun onStop() {
        cameraModel.voice.stop()
        super.onStop()
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        setContent {
            MaterialTheme(colorScheme = darkColorScheme(
                background = Color(0xFF080F1D), onBackground = Color.White,
                surface = Color(0xFF142137), primary = Color(0xFF80BFFF)
            )) { Home() }
        }
    }

    @Composable
    private fun Home() {
        var scanning by remember { mutableStateOf(false) }
        var packet by rememberSaveable { mutableStateOf(false) }
        var denied by rememberSaveable { mutableStateOf(false) }
        val permission = rememberLauncherForActivityResult(
            ActivityResultContracts.RequestPermission()
        ) { granted ->
            denied = !granted
            scanning = granted
        }
        val connect = {
            model.error = null
            permission.launch(Manifest.permission.CAMERA)
        }
        BackHandler(scanning || packet) {
            scanning = false
            packet = false
        }
        if (packet) {
            PackageScreen(cameraModel) { packet = false }
            return
        }
        Surface(Modifier.fillMaxSize(), color = MaterialTheme.colorScheme.background) {
            Column(
                Modifier.safeDrawingPadding()
                    .then(if (scanning) Modifier else Modifier.verticalScroll(rememberScrollState()))
                    .padding(20.dp),
                horizontalAlignment = Alignment.CenterHorizontally,
                verticalArrangement = Arrangement.spacedBy(18.dp)
            ) {
                if (scanning) {
                    Scanner(this@MainActivity, back = { scanning = false }, scanned = {
                        scanning = false
                        model.load(it)
                    }, failed = {
                        scanning = false
                        model.error = "Камера недоступна. Закройте другие приложения камеры и повторите."
                    })
                    return@Column
                }
                if (model.busy) {
                    CircularProgressIndicator()
                    return@Column
                }
                val address = model.address
                var showConnection by rememberSaveable { mutableStateOf(false) }
                IconButton(
                    onClick = { if (address == null) connect() else showConnection = true },
                    modifier = Modifier.align(Alignment.End)
                        .semantics { contentDescription = "Настройки подключения" }
                ) {
                    Text("⚙", style = MaterialTheme.typography.headlineSmall)
                }
                if (showConnection && address != null) {
                    AlertDialog(
                        onDismissRequest = { showConnection = false },
                        title = { Text("Подключение к ПК") },
                        text = { Text(address) },
                        confirmButton = {
                            TextButton(onClick = {
                                showConnection = false
                                connect()
                            }) { Text("Сменить подключение") }
                        },
                        dismissButton = {
                            TextButton(onClick = { showConnection = false }) { Text("Закрыть") }
                        }
                    )
                }
                model.error?.let { Text(it, color = MaterialTheme.colorScheme.error) }
                if (denied) {
                    Text("Для сканирования разрешите доступ к камере и повторите подключение.")
                    OutlinedButton(onClick = {
                        startActivity(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS,
                            Uri.fromParts("package", packageName, null)))
                    }) { Text("Настройки приложения") }
                }
                BoxMark()
                Text("Сканер вещей", style = MaterialTheme.typography.headlineLarge,
                    fontWeight = FontWeight.Bold)
                if (address == null) Text("Собирайте фотографии и голосовые заметки для домашнего каталога.",
                    textAlign = TextAlign.Center)
                val shape = RoundedCornerShape(18.dp)
                Button(
                    onClick = { if (address == null) connect() else packet = true },
                    shape = shape,
                    modifier = Modifier.fillMaxWidth().heightIn(min = 60.dp).background(
                        Brush.horizontalGradient(listOf(Color(0xFF2878F8), Color(0xFF1549D3))), shape),
                    colors = ButtonDefaults.buttonColors(containerColor = Color.Transparent,
                        contentColor = Color.White)
                ) {
                    Text(if (address == null) "Подключиться к компьютеру" else "＋ Добавить вещь",
                        style = MaterialTheme.typography.titleMedium)
                }
                if (address == null) Panel {
                    Text("Как подключиться", style = MaterialTheme.typography.titleLarge)
                    Text("1. Откройте склад в HomeKeeper на ПК.")
                    Text("2. В окне «Приём» включите приём в домашней сети.")
                    Text("3. Отсканируйте QR-код с экрана ПК.")
                } else Panel {
                    QueueStatus(cameraModel)
                }
            }
        }
    }
}

@Composable
private fun Panel(content: @Composable ColumnScope.() -> Unit) {
    Surface(Modifier.fillMaxWidth(), shape = RoundedCornerShape(22.dp)) {
        Column(Modifier.padding(20.dp), verticalArrangement = Arrangement.spacedBy(12.dp),
            content = content)
    }
}

@Composable
private fun BoxMark() {
    Canvas(Modifier.size(124.dp)) {
        val blue = Color(0xFF67B3FF)
        fun line(a: Offset, b: Offset) = drawLine(blue, a, b, 3.dp.toPx())
        val r = size.width * .46f
        for (x in listOf(-1, 1)) for (y in listOf(-1, 1)) {
            val p = center + Offset(r * x, r * y)
            line(p, p - Offset(r * x / 3, 0f))
            line(p, p - Offset(0f, r * y / 3))
        }
        val w = r * .65f
        val top = center - Offset(0f, w)
        val bottom = center + Offset(0f, w)
        line(center, bottom)
        for (side in listOf(-w, w)) {
            val a = center + Offset(side, -w / 2)
            val b = center + Offset(side, w / 2)
            line(top, a)
            line(a, center)
            line(a, b)
            line(b, bottom)
        }
    }
}

@Composable
private fun PackageScreen(cameraModel: CameraModel, back: () -> Unit) {
    Surface(Modifier.fillMaxSize(), color = MaterialTheme.colorScheme.background) {
        Column(
            modifier = Modifier.safeDrawingPadding()
                .verticalScroll(rememberScrollState())
                .padding(24.dp),
            verticalArrangement = Arrangement.spacedBy(16.dp)
        ) {
            TextButton(onClick = back) { Text("← Назад") }
            Text("Новая вещь", style = MaterialTheme.typography.headlineLarge)
            PacketPhotos(cameraModel)
            Text("Голосовое описание", style = MaterialTheme.typography.titleMedium)
            VoiceControls(cameraModel)
            Button(
                onClick = cameraModel::send,
                enabled = cameraModel.photos.isNotEmpty() && !cameraModel.busy && !cameraModel.voice.recording,
                modifier = Modifier.fillMaxWidth()
            ) {
                Text(when {
                    cameraModel.saving -> "Сохраняем…"
                    cameraModel.retry -> "Повторить"
                    else -> "Отправить на компьютер"
                })
            }
            QueueStatus(cameraModel)
        }
    }
}

@Composable
private fun QueueStatus(model: CameraModel) {
    val context = androidx.compose.ui.platform.LocalContext.current
    val permission = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) {
        model.networkResult(it)
    }
    LaunchedEffect(model.requestNetwork) {
        if (model.requestNetwork) {
            if (android.os.Build.VERSION.SDK_INT >= 37 &&
                context.checkSelfPermission(Manifest.permission.ACCESS_LOCAL_NETWORK) !=
                    android.content.pm.PackageManager.PERMISSION_GRANTED) {
                permission.launch(Manifest.permission.ACCESS_LOCAL_NETWORK)
            } else model.networkResult(true)
        }
    }
    Text(model.waiting?.let { "Ожидают отправки · $it" } ?: "Счётчик очереди недоступен",
        style = MaterialTheme.typography.titleMedium)
    if ((model.waiting ?: 0) > 0) Text("Пакеты сохранены на телефоне. Можно снимать дальше.")
    model.deliveryMessage?.let { Text(it) }
    if (model.waiting != 0) {
        TextButton(onClick = model::retryNow,
            enabled = !model.requestNetwork && !model.transmitting) {
            Text("Повторить сейчас")
        }
    }
    var selected by remember { mutableStateOf<List<java.io.File>?>(null) }
    if (model.copies.isNotEmpty()) {
        TextButton(onClick = { selected = model.copies }) {
            Text("Очистить доставленные копии · ${model.copies.size}")
        }
    }
    selected?.let { files ->
        AlertDialog(onDismissRequest = { selected = null },
            title = { Text("Удалить копии с телефона?") },
            text = { Text("Доставленных пакетов — ${files.size}. Очередь, оригиналы галереи и данные на ПК сохранятся.") },
            confirmButton = { TextButton(onClick = { selected = null; model.clean(files) }) { Text("Удалить") } },
            dismissButton = { TextButton(onClick = { selected = null }) { Text("Отмена") } })
    }
}
