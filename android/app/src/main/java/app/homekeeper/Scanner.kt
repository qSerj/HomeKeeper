package app.homekeeper

import androidx.camera.core.ImageProxy
import androidx.camera.view.CameraController
import androidx.camera.view.LifecycleCameraController
import androidx.camera.view.PreviewView
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.core.content.ContextCompat
import androidx.lifecycle.LifecycleOwner
import com.google.zxing.*
import com.google.zxing.common.HybridBinarizer
import com.google.zxing.qrcode.QRCodeReader
import java.util.concurrent.Executors

private class QrAnalyzer {
    private val reader = QRCodeReader()
    private var pixels = ByteArray(0)

    fun decode(frame: ImageProxy): String? {
        try {
            val plane = frame.planes[0]
            val width = frame.width
            val height = frame.height
            if (pixels.size != width * height) pixels = ByteArray(width * height)
            val buffer = plane.buffer
            val start = buffer.position()
            for (row in 0 until height) {
                buffer.position(start + row * plane.rowStride)
                buffer.get(pixels, row * width, width)
            }
            val source = PlanarYUVLuminanceSource(
                pixels, width, height, 0, 0, width, height, false
            )
            return reader.decode(BinaryBitmap(HybridBinarizer(source))).text
        } catch (_: ReaderException) {
            return null
        } finally {
            frame.close()
        }
    }
}

@Composable
internal fun ColumnScope.Scanner(
    owner: LifecycleOwner,
    back: () -> Unit,
    scanned: (String) -> Unit,
    failed: () -> Unit
) {
    val context = LocalContext.current
    val controller = remember { LifecycleCameraController(context) }
    var torch by remember { mutableStateOf(false) }
    var flash by remember { mutableStateOf(false) }
    DisposableEffect(controller, owner) {
        val worker = Executors.newSingleThreadExecutor()
        val main = ContextCompat.getMainExecutor(context)
        val analyzer = QrAnalyzer()
        var active = true
        try {
            controller.setEnabledUseCases(CameraController.IMAGE_ANALYSIS)
            controller.setImageAnalysisAnalyzer(worker) { frame ->
                val result = analyzer.decode(frame)
                if (result != null) main.execute {
                    if (active) {
                        active = false
                        scanned(result)
                    }
                }
            }
            controller.bindToLifecycle(owner)
            val ready = controller.initializationFuture
            ready.addListener({
                if (active) {
                    try {
                        ready.get()
                        flash = controller.cameraInfo?.hasFlashUnit() == true
                    } catch (_: Exception) {
                        failed()
                    }
                }
            }, main)
        } catch (_: RuntimeException) {
            failed()
        }
        onDispose {
            active = false
            controller.clearImageAnalysisAnalyzer()
            controller.unbind()
            worker.shutdown()
        }
    }

    Row(verticalAlignment = Alignment.CenterVertically) {
        TextButton(onClick = back) { Text("← Назад") }
        Text("Подключение", style = MaterialTheme.typography.titleLarge)
    }
    Box(Modifier.fillMaxWidth().weight(1f).clip(RoundedCornerShape(24.dp))) {
        AndroidView(factory = { ctx ->
            PreviewView(ctx).apply {
                implementationMode = PreviewView.ImplementationMode.COMPATIBLE
                this.controller = controller
            }
        }, modifier = Modifier.fillMaxSize())
        Canvas(Modifier.fillMaxSize()) {
            val r = size.minDimension * .4f
            for (x in listOf(-1, 1)) for (y in listOf(-1, 1)) {
                val corner = center + Offset(r * x, r * y)
                drawLine(Color.White, corner, corner - Offset(r * x / 4, 0f), 4.dp.toPx())
                drawLine(Color.White, corner, corner - Offset(0f, r * y / 4), 4.dp.toPx())
            }
            drawLine(Color(0xFF409BFF), center - Offset(r, 0f), center + Offset(r, 0f), 2.dp.toPx())
        }
    }
    Text("Наведите камеру на QR-код в окне HomeKeeper на компьютере.")
    if (flash) OutlinedButton(
        onClick = {
            torch = !torch
            controller.enableTorch(torch)
        }, shape = CircleShape
    ) { Text(if (torch) "Выключить фонарик" else "Фонарик") }
}
