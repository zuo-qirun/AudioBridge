package dev.audiobridge

import android.Manifest
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.compose.setContent
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.*
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import com.journeyapps.barcodescanner.ScanContract
import com.journeyapps.barcodescanner.ScanOptions
import rikka.shizuku.Shizuku

class MainActivity : ComponentActivity() {
    private var ready by mutableStateOf(false)
    private var granted by mutableStateOf(false)
    private fun refresh() {
        ready = runCatching { Shizuku.pingBinder() && Shizuku.getVersion() >= 13 }.getOrDefault(false)
        granted = ready && runCatching { Shizuku.checkSelfPermission() == PackageManager.PERMISSION_GRANTED }.getOrDefault(false)
    }
    private val permission = Shizuku.OnRequestPermissionResultListener { _, _ -> refresh() }
    private val received = Shizuku.OnBinderReceivedListener { refresh() }
    private val died = Shizuku.OnBinderDeadListener { refresh() }
    override fun onResume() { super.onResume(); refresh() }
    override fun onCreate(state: Bundle?) {
        super.onCreate(state)
        Shizuku.addBinderReceivedListenerSticky(received)
        Shizuku.addBinderDeadListener(died)
        Shizuku.addRequestPermissionResultListener(permission)
        setContent {
            val colors = if (isSystemInDarkTheme()) darkColorScheme(primary = Color(0xFF70D9C8))
                else lightColorScheme(primary = Color(0xFF006B60), surface = Color(0xFFF6F9F8),
                    primaryContainer = Color(0xFFD2F4EA), onPrimaryContainer = Color(0xFF003930))
            MaterialTheme(colorScheme = colors) { Surface(Modifier.fillMaxSize()) { Home() } }
        }
    }
    override fun onDestroy() {
        Shizuku.removeBinderReceivedListener(received)
        Shizuku.removeBinderDeadListener(died)
        Shizuku.removeRequestPermissionResultListener(permission)
        super.onDestroy()
    }

    @Composable private fun Home() {
        val current by status.collectAsState()
        val paired = saved()
        var editing by rememberSaveable { mutableStateOf(false) }
        var host by rememberSaveable { mutableStateOf("") }
        var pin by rememberSaveable { mutableStateOf("") }
        var code by rememberSaveable { mutableStateOf("") }
        var error by remember { mutableStateOf("") }
        var computers by remember { mutableStateOf<Map<String, String>>(emptyMap()) }
        var mode by rememberSaveable { mutableStateOf(preferences().getString("mode", "fast")!!) }
        val notify = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) {}
        val scanner = rememberLauncherForActivityResult(ScanContract()) { result ->
            result.contents?.let { value ->
                runCatching { Target.parse(value) }.onSuccess {
                    host = it.host; pin = it.pin; code = it.secret; editing = true; error = ""
                }.onFailure { error = "请扫描 AudioBridge 电脑版生成的二维码" }
            }
        }
        DisposableEffect(current.running) {
            lateinit var discovery: Discovery
            discovery = Discovery(this@MainActivity) { runOnUiThread { computers = discovery.hosts.toMap() } }
            if (!current.running) discovery.start()
            onDispose { discovery.close() }
        }
        fun start(test: Boolean) {
            error = ""
            val service = Intent(this, BridgeService::class.java)
            if (test) service.action = "TEST"
            else {
                if (editing || paired == null) {
                    val pair = "AB1|${host.trim()}|${pin.trim().uppercase().replace(" ", "")}|${code.trim()}"
                    try { Target.parse(pair) } catch (e: Exception) {
                        error = e.message?.takeUnless { it.startsWith("Failed") } ?: "请核对地址、指纹和 8 位配对码"
                        return
                    }
                    service.putExtra("pair", pair)
                    editing = false
                }
                preferences().edit().putString("mode", mode).apply()
                service.putExtra("mode", mode)
            }
            if (Build.VERSION.SDK_INT >= 33 && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED)
                notify.launch(Manifest.permission.POST_NOTIFICATIONS)
            startForegroundService(service)
        }

        Column(Modifier.safeDrawingPadding().verticalScroll(rememberScrollState()).padding(22.dp),
            verticalArrangement = Arrangement.spacedBy(14.dp)) {
            Text("AudioBridge", style = MaterialTheme.typography.headlineMedium, fontWeight = FontWeight.Bold)
            Surface(shape = RoundedCornerShape(22.dp), color = MaterialTheme.colorScheme.primaryContainer) {
                Column(Modifier.fillMaxWidth().padding(20.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text(current.text, style = MaterialTheme.typography.titleLarge, fontWeight = FontWeight.SemiBold)
                    Text(current.detail.ifBlank { "将手机媒体声音发送到电脑，与电脑声音一起播放。" })
                    if (current.running) Button(onClick = { stopService(Intent(this@MainActivity, BridgeService::class.java)) }) {
                        Text("停止流转")
                    }
                }
            }
            if (!current.running) {
                Text("系统内录", style = MaterialTheme.typography.titleMedium)
                when {
                    !ready -> Text("请先启动 Shizuku v13 或更新版本，再返回此页面。")
                    !granted -> Button(onClick = { runCatching { Shizuku.requestPermission(42) }
                        .onFailure { error = "请在 Shizuku 中允许 AudioBridge" } }) { Text("授权 Shizuku") }
                    else -> {
                        Text("Shizuku 已授权 · 自检时请播放媒体")
                        OutlinedButton(onClick = { start(true) }) { Text("自检内录 2 秒") }
                    }
                }
                HorizontalDivider()
                Text("接收电脑", style = MaterialTheme.typography.titleMedium)
                if (paired != null && !editing) {
                    Text("已配对  ·  ${paired.host}")
                    Row {
                        TextButton(onClick = { editing = true; code = ""; pin = "" }) { Text("更换电脑") }
                        TextButton(onClick = {
                            preferences().edit().remove("host").remove("secret").remove("pin").apply()
                            code = ""; pin = ""; editing = true
                        }) { Text("取消配对") }
                    }
                } else {
                    Text("打开电脑端的「配对手机」，两台设备需在同一局域网。")
                    OutlinedButton(onClick = { scanner.launch(ScanOptions().setDesiredBarcodeFormats(ScanOptions.QR_CODE)
                        .setBeepEnabled(false).setOrientationLocked(false).setPrompt("扫描电脑上的配对码")) },
                        modifier = Modifier.fillMaxWidth()) { Text("扫描电脑二维码") }
                    computers.forEach { (name, address) ->
                        TextButton(onClick = { host = address; editing = true }) { Text("$name  ·  $address") }
                    }
                    if (editing) {
                        OutlinedTextField(host, { host = it }, label = { Text("电脑 IPv4 地址") }, singleLine = true, modifier = Modifier.fillMaxWidth())
                        OutlinedTextField(pin, { pin = it }, label = { Text("电脑指纹") }, singleLine = true, modifier = Modifier.fillMaxWidth())
                        OutlinedTextField(code, { code = it }, label = { Text("8 位配对码") }, singleLine = true,
                            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number), modifier = Modifier.fillMaxWidth())
                        if (paired != null) TextButton(onClick = { editing = false }) { Text("返回已配对电脑") }
                    } else TextButton(onClick = { editing = true }) { Text("手动输入") }
                }
                Text("传输模式", style = MaterialTheme.typography.titleMedium)
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    listOf("低延迟", "高保真", "弱网").forEachIndexed { i, name ->
                        FilterChip(mode == modes[i], { mode = modes[i] }, label = { Text(name) })
                    }
                }
                Text(when (mode) {
                    "opus" -> "Opus · 128 kbps · 40 ms 起始缓冲 · 自适应"
                    "hifi" -> "无损 PCM · 48 kHz 立体声 · 50 ms 起步，优先抗抖动"
                    else -> "无损 PCM · 48 kHz 立体声 · 25 ms 起步，优先低延迟"
                }, style = MaterialTheme.typography.bodyMedium)
                if (error.isNotEmpty()) Text(error, color = MaterialTheme.colorScheme.error)
                Button(onClick = { start(false) }, enabled = granted && (editing || paired != null),
                    modifier = Modifier.fillMaxWidth().height(52.dp)) { Text("开始流转") }
            }
            Text("仅在电脑输出就绪后转发系统媒体音频。可从通知栏停止，断开后手机可能恢复外放。",
                style = MaterialTheme.typography.bodySmall)
        }
    }
}
