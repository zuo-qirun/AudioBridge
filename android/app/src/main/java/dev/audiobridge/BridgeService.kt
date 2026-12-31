package dev.audiobridge

import android.app.*
import android.content.*
import android.net.wifi.WifiManager
import android.os.*
import kotlinx.coroutines.flow.MutableStateFlow
import rikka.shizuku.Shizuku
import java.io.IOException
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.util.concurrent.CompletableFuture
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import javax.net.ssl.SSLHandshakeException
import kotlin.concurrent.thread

data class Status(val running: Boolean = false, val text: String = "尚未连接", val detail: String = "")
val status = MutableStateFlow(Status())

fun Context.preferences() = getSharedPreferences("bridge", Context.MODE_PRIVATE)
fun Context.saved(): Target? = preferences().run {
    runCatching { Target(getString("host", "")!!, getString("pin", "")!!, getString("secret", "")!!) }.getOrNull()
}

class BridgeService : Service(), ServiceConnection {
    private val service = CompletableFuture<ICapture>()
    private val args by lazy { Shizuku.UserServiceArgs(ComponentName(this, Capture::class.java))
        .daemon(false).processNameSuffix("capture").version(2) }
    private val notifications by lazy { getSystemService(NotificationManager::class.java) }
    private val discovery by lazy { Discovery(this) }
    private var worker: Thread? = null
    @Volatile private var closing = false
    @Volatile private var connection: Control? = null
    private var bound = false

    private fun notification(text: String): Notification {
        val stop = PendingIntent.getService(this, 1, Intent(this, BridgeService::class.java).setAction("STOP"),
            PendingIntent.FLAG_IMMUTABLE)
        val open = PendingIntent.getActivity(this, 2, Intent(this, MainActivity::class.java), PendingIntent.FLAG_IMMUTABLE)
        return Notification.Builder(this, "session")
            .setSmallIcon(R.drawable.bridge).setContentTitle("AudioBridge").setContentText(text)
            .setContentIntent(open).setOngoing(true).setOnlyAlertOnce(true)
            .addAction(Notification.Action.Builder(null, "停止流转", stop).build()).build()
    }

    private fun report(text: String, detail: String = "") {
        if (closing) return
        val previous = status.value.text
        status.value = Status(true, text, detail)
        if (text != previous) notifications.notify(1, notification(text))
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (intent == null || intent.action == "STOP") {
            stopSelf()
            return START_NOT_STICKY
        }
        if (worker != null) return START_NOT_STICKY
        notifications.createNotificationChannel(NotificationChannel("session", "音频流转", NotificationManager.IMPORTANCE_LOW))
        startForeground(1, notification("准备连接"))
        report("正在连接 Shizuku")
        val probe = intent.action == "TEST"
        try {
            Shizuku.bindUserService(args, this)
            bound = true
        } catch (e: Exception) {
            status.value = Status(false, "请先启动并授权 Shizuku", e.message.orEmpty())
            stopSelf()
            return START_NOT_STICKY
        }
        if (!probe) discovery.start()
        worker = thread(name = "BridgeControl") {
            var result = Status(false, "已停止流转")
            try {
                val capture = service.get(10, TimeUnit.SECONDS)
                if (probe) result = test(capture)
                else {
                    val target = intent.getStringExtra("pair")?.let(Target::parse) ?: checkNotNull(saved())
                    stream(capture, target, intent.getStringExtra("mode") ?: "fast")
                }
            } catch (e: Exception) {
                if (!closing) result = Status(false, "无法继续", e.message ?: "请检查 Shizuku v13 和内录权限")
            } finally {
                if (!closing) {
                    status.value = result
                    stopSelf()
                }
            }
        }
        return START_NOT_STICKY
    }

    private fun test(capture: ICapture): Status {
        report("正在自检", "请保持手机媒体播放，约需 2 秒")
        val error = capture.start()
        check(error.isEmpty()) { error }
        var peak = 0
        var audible = 0
        try {
            CaptureReader(capture).use { reader ->
                repeat(400) {
                    if (closing) throw InterruptedException()
                    val frame = reader.next()
                    if (it < 50) return@repeat
                    var framePeak = 0
                    for (i in frame.indices step 2) {
                        val sample = (frame[i].toInt() and 255) or (frame[i + 1].toInt() shl 8)
                        framePeak = maxOf(framePeak, kotlin.math.abs(sample))
                    }
                    peak = maxOf(peak, framePeak)
                    if (framePeak > 0) audible++
                }
            }
        } finally { capture.stop() }
        return if (audible >= 20) Status(false, "内录有信号", "400 帧 · 峰值 $peak / 32768 · 已释放内录")
        else Status(false, "未检测到持续信号", "请播放普通本地媒体后重试，检查系统和播放器是否允许内录")
    }

    private fun stream(capture: ICapture, initial: Target, mode: String) {
        var target = initial
        var delay = 1000L
        while (!closing) {
            try {
                report("正在连接电脑", target.host)
                Control(target).use { control ->
                    connection = control
                    target = control.connect(target, mode)
                    preferences().edit().putString("host", target.host).putString("pin", target.pin)
                        .putString("secret", target.secret).apply()
                    delay = 1000L
                    session(control, capture, target.host, mode)
                }
            } catch (e: PairingException) { throw e }
            catch (e: IOException) {
                if (closing) break
                if (e is SSLHandshakeException && target.secret.length == 8)
                    throw IllegalStateException("电脑证书不匹配，请核对指纹或重新扫码")
                report("连接中断，自动重试", "${e.message} · ${delay / 1000} 秒后重连")
                Thread.sleep(delay)
                val found = discovery.hosts.entries.firstOrNull { it.key.endsWith("-" + target.pin.take(6)) }
                val host = found?.value
                if (host != null) target = target.copy(host = if (host == target.host) initial.host else host)
                delay = minOf(8000L, delay * 2)
            } finally { connection = null }
        }
    }

    private fun session(control: Control, capture: ICapture, host: String, mode: String) {
        var audio: Sender? = null
        var rtt = 0L
        try {
            while (!closing) {
                audio?.failure?.let {
                    if (it is IOException) throw it
                    throw IllegalStateException("音频发送中止 · ${it.message}")
                }
                val start = SystemClock.elapsedRealtime()
                val answer = control.exchange("PING $rtt")
                rtt = SystemClock.elapsedRealtime() - start
                when {
                    answer == "WAIT" -> {
                        audio?.close()
                        audio = null
                        report("已连接 · 等待输出设备", "手机保留本地播放，电脑输出就绪后自动流转")
                    }
                    answer.startsWith("PLAY ") -> {
                        check(audio == null)
                        audio = Sender(capture, host, mode, answer.substring(5))
                        report("正在启动内录", host)
                    }
                    answer == "LIVE" -> {
                        val sender = checkNotNull(audio)
                        val signal = if (sender.silent) " · 连续静音" else ""
                        report("正在流转", "$host · 往返 $rtt ms · ${sender.count} 帧$signal")
                    }
                    answer == "NOAUDIO" -> throw IOException("电脑未收到音频，请检查 UDP 48372")
                    else -> throw IOException("电脑协议不兼容")
                }
                Thread.sleep(500)
            }
        } finally { audio?.close() }
    }

    private inner class Sender(val capture: ICapture, host: String, mode: String, key: String) : AutoCloseable {
        private fun wifiLock(type: Int) = runCatching {
            applicationContext.getSystemService(WifiManager::class.java)
                .createWifiLock(type, "AudioBridge:stream")
                .apply { acquire() }
        }.getOrNull()

        private val active = AtomicBoolean(true)
        @Volatile var failure: Throwable? = null
        @Volatile var count = 0L
        @Volatile var silent = false
        private val runner = thread(name = "BridgeAudio") {
            val wake = getSystemService(PowerManager::class.java).newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "AudioBridge:send")
            wake.setReferenceCounted(false)
            val wifi = wifiLock(WifiManager.WIFI_MODE_FULL_LOW_LATENCY)
            // Low latency mode requires an interactive screen. Pre-Android 14
            // devices also have a separate performance lock for background audio.
            @Suppress("DEPRECATION")
            val background = if (Build.VERSION.SDK_INT < 34) wifiLock(WifiManager.WIFI_MODE_FULL_HIGH_PERF) else null
            try {
                Process.setThreadPriority(Process.THREAD_PRIORITY_AUDIO)
                wake.acquire(30 * 60_000L)
                val packets = PacketWriter(key)
                val address = InetAddress.getByName(host)
                DatagramSocket().use { udp ->
                    runCatching { udp.trafficClass = 32 shl 2 } // DSCP CS4, best-effort hint for interactive media.
                    udp.connect(address, PORT)
                    (if (mode == "opus") Encoder() else null).use { encoder ->
                        if (!active.get() || closing) return@thread
                        val error = capture.start()
                        check(error.isEmpty()) { error }
                        CaptureReader(capture).use { reader ->
                            android.util.Log.i("AudioBridge", if (reader.shared) "PCM shared batch" else "PCM binder fallback")
                            val buffer = ByteArray(1275 + 24)
                            val packet = DatagramPacket(buffer, buffer.size, address, PORT)
                            var quiet = 0
                            while (active.get() && !closing) {
                                val pcm = reader.next()
                                check(pcm.size == FRAME_BYTES)
                                quiet = if (pcm.all { it == 0.toByte() }) quiet + 1 else 0
                                silent = quiet > 600
                                packet.length = packets.wrapInto(encoder?.compress(pcm) ?: pcm, buffer)
                                udp.send(packet)
                                count++
                                if (count % 240000L == 0L) wake.acquire(30 * 60_000L)
                            }
                        }
                    }
                }
            } catch (e: Exception) { failure = e }
            catch (e: LinkageError) { failure = e }
            finally {
                runCatching { capture.stop() }
                runCatching { background?.release() }
                runCatching { wifi?.release() }
                if (wake.isHeld) wake.release()
            }
        }
        override fun close() {
            active.set(false)
            runner.join(1800)
            check(!runner.isAlive) { "内录未及时退出" }
        }
    }

    override fun onServiceConnected(name: ComponentName, binder: IBinder) {
        service.complete(ICapture.Stub.asInterface(binder))
    }
    override fun onServiceDisconnected(name: ComponentName) {
        if (!closing) {
            status.value = Status(false, "Shizuku 已断开", "请重新启动后再连接")
            stopSelf()
        }
    }
    override fun onBind(intent: Intent?): IBinder? = null
    override fun onDestroy() {
        closing = true
        worker?.interrupt()
        val old = connection
        thread { runCatching { old?.close() } }
        discovery.close()
        if (bound) runCatching { Shizuku.unbindUserService(args, this, true) }
        if (status.value.running) status.value = Status(false, "已停止流转")
        super.onDestroy()
    }
}
