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
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.foundation.*
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.collectIsPressedAsState
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.journeyapps.barcodescanner.ScanContract
import com.journeyapps.barcodescanner.ScanOptions
import rikka.shizuku.Shizuku
import kotlin.math.roundToInt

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
            val colors = if (isSystemInDarkTheme()) darkColorScheme(
                primary = Color(0xFF74D9C8), onPrimary = Color(0xFF00382F),
                primaryContainer = Color(0xFF0B4C43), onPrimaryContainer = Color(0xFFA6F2E4),
                secondary = Color(0xFFB2CCC7), onSecondary = Color(0xFF1D3531),
                secondaryContainer = Color(0xFF344B47), onSecondaryContainer = Color(0xFFCDE8E3),
                background = Color(0xFF0C1513), onBackground = Color(0xFFE1E9E6),
                surface = Color(0xFF121C1A), onSurface = Color(0xFFE1E9E6),
                surfaceVariant = Color(0xFF273431), onSurfaceVariant = Color(0xFFC0CEC9),
                outline = Color(0xFF8A9A95), outlineVariant = Color(0xFF3E4D49),
                error = Color(0xFFFFB4AB), errorContainer = Color(0xFF5C1A16), onErrorContainer = Color(0xFFFFDAD5)
            ) else lightColorScheme(
                primary = Color(0xFF0E7C6F), onPrimary = Color.White,
                primaryContainer = Color(0xFFCBF3E8), onPrimaryContainer = Color(0xFF00382F),
                secondary = Color(0xFF4B635F), onSecondary = Color.White,
                secondaryContainer = Color(0xFFCDE8E3), onSecondaryContainer = Color(0xFF07201D),
                background = Color(0xFFF3F8F6), onBackground = Color(0xFF17211F),
                surface = Color(0xFFFFFFFF), onSurface = Color(0xFF17211F),
                surfaceVariant = Color(0xFFE7F0ED), onSurfaceVariant = Color(0xFF4C5F5B),
                outline = Color(0xFF6F817D), outlineVariant = Color(0xFFC4D3CF),
                error = Color(0xFFBA1A1A), errorContainer = Color(0xFFFFDAD6), onErrorContainer = Color(0xFF410002)
            )
            MaterialTheme(colorScheme = colors) {
                Surface(Modifier.fillMaxSize(), color = colors.background) { Home() }
            }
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
        val colors = MaterialTheme.colorScheme
        var editing by rememberSaveable { mutableStateOf(false) }
        var host by rememberSaveable { mutableStateOf("") }
        var pin by rememberSaveable { mutableStateOf("") }
        var code by rememberSaveable { mutableStateOf("") }
        var error by remember { mutableStateOf("") }
        var computers by remember { mutableStateOf<Map<String, String>>(emptyMap()) }
        var direction by rememberSaveable { mutableStateOf(preferences().getString("direction", "send")!!) }
        var sendMode by rememberSaveable { mutableStateOf(preferences().getString("mode", "fast")!!) }
        var recvMode by rememberSaveable { mutableStateOf(preferences().getString("recvMode", "fast")!!) }
        var targetMs by remember { mutableIntStateOf(receiveTargetMs()) }
        val mode = if (direction == "recv") recvMode else sendMode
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

        fun launch(test: Boolean, switch: Boolean = false) {
            error = ""
            val service = Intent(this, BridgeService::class.java)
            if (test) service.action = "TEST"
            else {
                if (!switch && (editing || paired == null)) {
                    val pair = "AB1|${host.trim()}|${pin.trim().uppercase().replace(" ", "")}|${code.trim()}"
                    try { Target.parse(pair) } catch (e: Exception) {
                        error = e.message?.takeUnless { it.startsWith("Failed") } ?: "请核对地址、指纹和 8 位配对码"
                        return
                    }
                    service.putExtra("pair", pair)
                    editing = false
                }
                val chosenMode = if (direction == "recv") recvMode else sendMode
                preferences().edit().putString(if (direction == "recv") "recvMode" else "mode", chosenMode)
                    .putString("direction", direction).apply()
                service.putExtra("mode", chosenMode)
                service.putExtra("direction", direction)
                if (switch) service.action = "SWITCH"
            }
            if (Build.VERSION.SDK_INT >= 33 && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED)
                notify.launch(Manifest.permission.POST_NOTIFICATIONS)
            startForegroundService(service)
        }
        fun chooseDirection(value: String) {
            if (direction == value) return
            direction = value
            error = ""
            if (current.running) launch(false, switch = true)
        }
        fun chooseMode(value: String) {
            if (mode == value) return
            if (direction == "recv") recvMode = value else sendMode = value
            error = ""
            if (current.running) launch(false, switch = true)
        }

        Box(Modifier.fillMaxSize().background(
            Brush.verticalGradient(listOf(colors.primary.copy(alpha = if (isSystemInDarkTheme()) 0.12f else 0.09f), colors.background))
        )) {
            Column(Modifier.fillMaxSize().safeDrawingPadding().verticalScroll(rememberScrollState())
                .padding(horizontal = 20.dp, vertical = 16.dp), verticalArrangement = Arrangement.spacedBy(18.dp)) {
                Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                    Column(Modifier.weight(1f)) {
                        Text("AudioBridge", style = MaterialTheme.typography.headlineMedium,
                            fontWeight = FontWeight.ExtraBold, letterSpacing = (-0.5).sp)
                        Text("手机与电脑的声音，双向流转", style = MaterialTheme.typography.bodyMedium,
                            color = colors.onSurfaceVariant)
                    }
                    Surface(shape = RoundedCornerShape(999.dp),
                        color = if (current.running) colors.primaryContainer else colors.surfaceVariant) {
                        Row(Modifier.padding(horizontal = 12.dp, vertical = 6.dp),
                            verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                            Box(Modifier.size(6.dp).clip(CircleShape)
                                .background(if (current.running) colors.primary else colors.outline))
                            Text(if (current.running) "流转中" else "未连接", style = MaterialTheme.typography.labelMedium,
                                fontWeight = FontWeight.Medium,
                                color = if (current.running) colors.onPrimaryContainer else colors.onSurfaceVariant)
                        }
                    }
                }

                StatusPanel(current, direction) {
                    stopService(Intent(this@MainActivity, BridgeService::class.java))
                }

                Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    SectionTitle("流转方向", if (current.running) "切换会自动重连" else null)
                    Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                        ChoiceCard(direction == "send", "手机 → 电脑", "手机声音送到电脑",
                            Modifier.weight(1f)) { chooseDirection("send") }
                        ChoiceCard(direction == "recv", "电脑 → 手机", "电脑声音送到手机",
                            Modifier.weight(1f)) { chooseDirection("recv") }
                    }
                    if (direction == "recv") {
                        PlaybackVolumeControl(preferences().outputPercent()) { value ->
                            preferences().edit().putInt(OutputVolume.Key, value).apply()
                        }
                    }
                    Spacer(Modifier.height(2.dp))
                    SectionTitle("传输模式", if (current.running) "切换会自动重连" else null)
                    Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                        listOf("低延迟", "高保真", "弱网").forEachIndexed { i, name ->
                            ChoiceCard(mode == modes[i], name, null, Modifier.weight(1f), compact = true) {
                                chooseMode(modes[i])
                            }
                        }
                    }
                    Text(if (direction == "recv" && targetMs > 0) {
                        (if (mode == "opus") "Opus · 128 kbps" else "无损 PCM · 48 kHz 立体声") +
                            " · 手动缓冲 $targetMs ms"
                    } else when (mode) {
                        "opus" -> "Opus · 128 kbps · 40 ms 起始缓冲 · 自适应"
                        "hifi" -> "无损 PCM · 48 kHz 立体声 · 50 ms 起步，优先抗抖动"
                        else -> "无损 PCM · 48 kHz 立体声 · 25 ms 起步，优先低延迟"
                    }, style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant,
                        modifier = Modifier.padding(horizontal = 2.dp))
                    if (direction == "recv") {
                        ReceiveBuffer(targetMs) { value ->
                            targetMs = AudioQueue.normalizeTarget(value)
                            preferences().edit().putInt("receiveTargetMs", targetMs).apply()
                        }
                    } else {
                        Text("接收缓冲在电脑端调节，手动设置优先于模式默认值。",
                            style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant)
                    }
                }

                AnimatedVisibility(visible = !current.running, enter = fadeIn(tween(200)), exit = fadeOut(tween(120))) {
                    Column(verticalArrangement = Arrangement.spacedBy(18.dp)) {
                        Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                            SectionTitle(if (direction == "send") "系统内录" else "接收电脑声音")
                            Panel {
                                if (direction == "send") {
                                    when {
                                        !ready -> Text("请先启动 Shizuku v13 或更新版本，再返回此页面。",
                                            style = MaterialTheme.typography.bodyMedium, color = colors.onSurfaceVariant)
                                        !granted -> Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                                            Text("需要 Shizuku 授权才能采集手机媒体声音。",
                                                style = MaterialTheme.typography.bodyMedium, color = colors.onSurfaceVariant)
                                            Button(onClick = {
                                                runCatching { Shizuku.requestPermission(42) }
                                                    .onFailure { error = "请在 Shizuku 中允许 AudioBridge" }
                                            }, shape = RoundedCornerShape(14.dp), modifier = Modifier.fillMaxWidth().height(48.dp)) {
                                                Text("授权 Shizuku", fontWeight = FontWeight.SemiBold)
                                            }
                                        }
                                        else -> Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                                            Row(verticalAlignment = Alignment.CenterVertically,
                                                horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                                                Box(Modifier.size(8.dp).clip(CircleShape).background(colors.primary))
                                                Text("Shizuku 已授权 · 自检时请播放媒体",
                                                    style = MaterialTheme.typography.bodyMedium, fontWeight = FontWeight.Medium)
                                            }
                                            OutlinedButton(onClick = { launch(true) },
                                                shape = RoundedCornerShape(14.dp), modifier = Modifier.fillMaxWidth().height(48.dp)) {
                                                Text("自检内录 2 秒")
                                            }
                                        }
                                    }
                                } else {
                                    Text("不需要 Shizuku。电脑端选择「电脑音源」后，手机会自动播放。建议把电脑端的「电脑音量」设为 100%。",
                                        style = MaterialTheme.typography.bodyMedium, color = colors.onSurfaceVariant)
                                }
                            }
                        }

                        Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                            SectionTitle("配对电脑")
                            Panel {
                                if (paired != null && !editing) {
                                    Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                                        Text("已配对", style = MaterialTheme.typography.labelLarge,
                                            color = colors.primary, fontWeight = FontWeight.SemiBold)
                                        Text(paired.host, style = MaterialTheme.typography.titleMedium,
                                            fontWeight = FontWeight.SemiBold)
                                        Row {
                                            TextButton(onClick = { editing = true; code = ""; pin = "" }) { Text("更换电脑") }
                                            TextButton(onClick = {
                                                preferences().edit().remove("host").remove("secret").remove("pin").apply()
                                                code = ""; pin = ""; editing = true
                                            }) { Text("取消配对") }
                                        }
                                    }
                                } else {
                                    Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                                        Text("打开电脑端的「配对手机」，两台设备需在同一局域网。",
                                            style = MaterialTheme.typography.bodyMedium, color = colors.onSurfaceVariant)
                                        OutlinedButton(onClick = {
                                            scanner.launch(ScanOptions().setDesiredBarcodeFormats(ScanOptions.QR_CODE)
                                                .setBeepEnabled(false).setOrientationLocked(false).setPrompt("扫描电脑上的配对码"))
                                        }, shape = RoundedCornerShape(14.dp), modifier = Modifier.fillMaxWidth().height(48.dp)) {
                                            Text("扫描电脑二维码")
                                        }
                                        computers.forEach { (name, address) ->
                                            TextButton(onClick = { host = address; editing = true },
                                                modifier = Modifier.fillMaxWidth()) { Text("$name  ·  $address") }
                                        }
                                        if (editing) {
                                            OutlinedTextField(host, { host = it }, label = { Text("电脑 IPv4 地址") },
                                                singleLine = true, shape = RoundedCornerShape(14.dp),
                                                modifier = Modifier.fillMaxWidth())
                                            OutlinedTextField(pin, { pin = it }, label = { Text("电脑指纹") },
                                                singleLine = true, shape = RoundedCornerShape(14.dp),
                                                modifier = Modifier.fillMaxWidth())
                                            OutlinedTextField(code, { code = it }, label = { Text("8 位配对码") },
                                                singleLine = true, shape = RoundedCornerShape(14.dp),
                                                keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
                                                modifier = Modifier.fillMaxWidth())
                                            if (paired != null) TextButton(onClick = { editing = false }) { Text("返回已配对电脑") }
                                        } else TextButton(onClick = { editing = true }) { Text("手动输入") }
                                    }
                                }
                            }
                        }

                        if (error.isNotEmpty()) {
                            Surface(shape = RoundedCornerShape(14.dp), color = colors.errorContainer,
                                modifier = Modifier.fillMaxWidth()) {
                                Text(error, color = colors.onErrorContainer, style = MaterialTheme.typography.bodyMedium,
                                    modifier = Modifier.padding(horizontal = 14.dp, vertical = 12.dp))
                            }
                        }

                        Button(onClick = { launch(false) },
                            enabled = (direction == "recv" || granted) && (editing || paired != null),
                            shape = RoundedCornerShape(18.dp),
                            modifier = Modifier.fillMaxWidth().height(56.dp)) {
                            Text("开始流转", style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.Bold)
                        }
                    }
                }

                Text("一次只流转一个方向，切换会自动重连。手机 → 电脑使用 Shizuku 内录；电脑 → 手机不需要。可从通知栏停止。",
                    style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant.copy(alpha = 0.82f),
                    lineHeight = 18.sp, modifier = Modifier.padding(bottom = 12.dp))
            }
        }
    }
}

@Composable
private fun PlaybackVolumeControl(initial: Int, onChange: (Int) -> Unit) {
    var percent by remember { mutableIntStateOf(initial) }
    fun update(value: Int) {
        if (value == percent) return
        percent = value
        onChange(value)
    }
    val colors = MaterialTheme.colorScheme
    Panel {
        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
            Text("应用输出音量", Modifier.weight(1f), style = MaterialTheme.typography.titleMedium)
            Text(if (percent == 0) "静音" else "$percent%", color = colors.primary,
                fontWeight = FontWeight.Bold, style = MaterialTheme.typography.titleMedium)
            TextButton(onClick = { update(100) }, enabled = percent != 100) { Text("还原") }
        }
        Slider(value = OutputVolume.toSlider(percent), valueRange = 0f..3f,
            onValueChange = { update(OutputVolume.fromSlider(it)) },
            modifier = Modifier.fillMaxWidth().semantics {
                contentDescription = "应用输出音量"
                stateDescription = "$percent%"
            })
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
            for (label in listOf("0%", "100% 原声", "300%", "1000%")) {
                Text(label, style = MaterialTheme.typography.labelSmall, color = colors.onSurfaceVariant)
            }
        }
        Text(if (percent > 100) "已开启峰值限制。音量过大或声音失真时请调低。" else
            "只调节 AudioBridge 播放的电脑声音，系统音量不变。",
            style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant,
            modifier = Modifier.padding(top = 8.dp))
    }
}

@Composable
private fun ReceiveBuffer(targetMs: Int, onChange: (Int) -> Unit) {
    val min = AudioQueue.MinTargetMs
    val max = AudioQueue.MaxTargetMs
    var draft by remember { mutableIntStateOf(targetMs.takeIf { it > 0 } ?: 20) }
    val automatic = targetMs == 0
    Panel {
        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
            Text("接收缓冲", Modifier.weight(1f), style = MaterialTheme.typography.titleMedium)
            Text(if (automatic) "自动" else "手动 · $draft ms", style = MaterialTheme.typography.labelLarge)
            Spacer(Modifier.width(10.dp))
            Switch(automatic, { onChange(if (it) 0 else draft) },
                modifier = Modifier.semantics { contentDescription = "自动调整接收缓冲" })
        }
        if (!automatic) {
            Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                TextButton(enabled = draft > min, onClick = { draft -= 5; onChange(draft) }) { Text("−5") }
                Slider(value = draft.toFloat(), onValueChange = { draft = AudioQueue.normalizeTarget(it.roundToInt()) },
                    onValueChangeFinished = { onChange(draft) }, valueRange = min.toFloat()..max.toFloat(),
                    steps = (max - min) / 5 - 1,
                    modifier = Modifier.weight(1f).semantics { contentDescription = "目标缓冲（毫秒）" })
                TextButton(enabled = draft < max, onClick = { draft += 5; onChange(draft) }) { Text("+5") }
            }
        }
        Text(if (automatic) "根据网络抖动调整。关闭自动后可手动调节。" else
            "可调 $min–$max ms。声音慢就调小，断续或声音过早就调大。蓝牙耳机还有自身延迟。",
            style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
    }
}

@Composable
private fun SectionTitle(text: String, trailing: String? = null) {
    Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
        Text(text, style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.SemiBold)
        Spacer(Modifier.weight(1f))
        if (trailing != null) Text(trailing, style = MaterialTheme.typography.labelMedium,
            color = MaterialTheme.colorScheme.onSurfaceVariant.copy(alpha = 0.8f))
    }
}

@Composable
private fun Panel(content: @Composable ColumnScope.() -> Unit) {
    val colors = MaterialTheme.colorScheme
    Surface(shape = RoundedCornerShape(22.dp), color = colors.surface,
        border = BorderStroke(1.dp, colors.outlineVariant.copy(alpha = 0.55f)), modifier = Modifier.fillMaxWidth()) {
        Column(Modifier.padding(18.dp), content = content)
    }
}

@Composable
private fun StatusPanel(current: Status, direction: String, onStop: () -> Unit) {
    val colors = MaterialTheme.colorScheme
    val container by animateColorAsState(
        if (current.running) colors.primaryContainer else colors.surface, tween(220), label = "statusContainer")
    val content by animateColorAsState(
        if (current.running) colors.onPrimaryContainer else colors.onSurface, tween(220), label = "statusContent")
    Surface(shape = RoundedCornerShape(28.dp), color = container,
        border = BorderStroke(1.dp, colors.outlineVariant.copy(alpha = 0.45f)), modifier = Modifier.fillMaxWidth()) {
        Column(Modifier.padding(22.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                if (current.running) PulseDot(colors.primary)
                else Box(Modifier.size(10.dp).clip(CircleShape).background(colors.outline))
                Text(current.text, style = MaterialTheme.typography.titleLarge, fontWeight = FontWeight.Bold,
                    color = content)
            }
            Text(current.detail.ifBlank {
                if (direction == "recv") "接收电脑系统声音，在手机上播放。"
                else "将手机媒体声音发送到电脑，与电脑声音一起播放。"
            }, style = MaterialTheme.typography.bodyMedium, color = content.copy(alpha = 0.78f), lineHeight = 21.sp)
            if (current.running) {
                Spacer(Modifier.height(2.dp))
                FilledTonalButton(onClick = onStop, shape = RoundedCornerShape(14.dp),
                    colors = ButtonDefaults.filledTonalButtonColors(
                        containerColor = colors.surface.copy(alpha = 0.72f), contentColor = content),
                    modifier = Modifier.fillMaxWidth().height(48.dp)) {
                    Text("停止流转", fontWeight = FontWeight.SemiBold)
                }
            }
        }
    }
}

@Composable
private fun PulseDot(color: Color) {
    val transition = rememberInfiniteTransition(label = "statusPulse")
    val alpha by transition.animateFloat(0.35f, 1f,
        infiniteRepeatable(tween(900, easing = FastOutSlowInEasing), RepeatMode.Reverse), label = "dotAlpha")
    Box(Modifier.size(10.dp).clip(CircleShape).background(color.copy(alpha = alpha)))
}

@Composable
private fun ChoiceCard(
    selected: Boolean,
    title: String,
    subtitle: String?,
    modifier: Modifier = Modifier,
    compact: Boolean = false,
    onClick: () -> Unit
) {
    val colors = MaterialTheme.colorScheme
    val background by animateColorAsState(
        if (selected) colors.primary else colors.surfaceVariant.copy(alpha = 0.55f), tween(180), label = "choiceBackground")
    val foreground by animateColorAsState(
        if (selected) colors.onPrimary else colors.onSurface, tween(180), label = "choiceForeground")
    val interaction = remember { MutableInteractionSource() }
    val pressed by interaction.collectIsPressedAsState()
    val scale by animateFloatAsState(if (pressed) 0.97f else 1f, tween(120), label = "choiceScale")
    val shape = RoundedCornerShape(if (compact) 16.dp else 20.dp)
    Column(
        modifier
            .graphicsLayer {
                scaleX = scale
                scaleY = scale
            }
            .clip(shape)
            .background(background)
            .border(1.dp, if (selected) Color.Transparent else colors.outlineVariant.copy(alpha = 0.75f), shape)
            .clickable(interactionSource = interaction, indication = LocalIndication.current, onClick = onClick)
            .padding(horizontal = 12.dp, vertical = if (compact) 12.dp else 16.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.Center
    ) {
        Text(title, color = foreground, fontWeight = FontWeight.SemiBold, fontSize = if (compact) 14.sp else 15.sp)
        if (subtitle != null) {
            Text(subtitle, color = foreground.copy(alpha = 0.78f), fontSize = 11.sp, textAlign = TextAlign.Center,
                modifier = Modifier.padding(top = 4.dp))
        }
    }
}
