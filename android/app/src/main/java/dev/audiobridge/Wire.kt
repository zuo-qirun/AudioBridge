package dev.audiobridge

import java.io.Closeable
import java.io.IOException
import java.net.InetSocketAddress
import java.nio.ByteBuffer
import java.security.MessageDigest
import java.security.cert.CertificateException
import java.security.cert.X509Certificate
import javax.crypto.Cipher
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLSocket
import javax.net.ssl.X509TrustManager

const val PORT = 48372
val modes = listOf("fast", "hifi", "opus")

data class Target(val host: String, val pin: String, val secret: String) {
    init {
        require(host.split('.').let { parts -> parts.size == 4 && parts.all {
            it.matches(Regex("[0-9]{1,3}")) && it.toInt() in 0..255
        } }) { "请输入电脑的 IPv4 地址" }
        require(pin.matches(Regex("[A-F0-9]{24}|[A-F0-9]{64}"))) { "请核对电脑指纹" }
        require(secret.matches(Regex("[0-9]{8}|[A-F0-9]{64}"))) { "请输入 8 位配对码" }
    }
    companion object {
        fun parse(value: String): Target {
            val fields = value.trim().split("|")
            require(fields.size == 4 && fields[0] == "AB1" && fields[3].length == 8) { "请输入 8 位配对码" }
            return Target(fields[1], fields[2], fields[3])
        }
    }
}

fun String.unhex(): ByteArray {
    require(length == 64 && all { it.digitToIntOrNull(16) != null })
    return ByteArray(32) { substring(it * 2, it * 2 + 2).toInt(16).toByte() }
}
private fun X509Certificate.fingerprint() =
    MessageDigest.getInstance("SHA-256").digest(encoded).joinToString("") { "%02X".format(it) }

private class PinTrust(private val pin: String) : X509TrustManager {
    override fun getAcceptedIssuers() = emptyArray<X509Certificate>()
    override fun checkClientTrusted(chain: Array<X509Certificate>, type: String) {
        throw CertificateException()
    }
    override fun checkServerTrusted(chain: Array<X509Certificate>, type: String) {
        val leaf = chain.firstOrNull() ?: throw CertificateException()
        leaf.checkValidity()
        if (!leaf.fingerprint().startsWith(pin)) throw CertificateException("电脑证书不匹配")
    }
}

class Control(target: Target) : Closeable {
    private val socket = SSLContext.getInstance("TLS").apply {
        init(null, arrayOf(PinTrust(target.pin)), null)
    }.socketFactory.createSocket() as SSLSocket

    fun connect(target: Target, mode: String): Target {
        require(mode in modes)
        socket.soTimeout = 3500
        socket.tcpNoDelay = true
        socket.connect(InetSocketAddress(target.host, PORT), 2500)
        socket.startHandshake()
        val pinned = (socket.session.peerCertificates.first() as X509Certificate).fingerprint()
        val result = exchange("AB1 ${target.secret} $mode")
        if (result == "DENIED") throw PairingException()
        if (result == "BUSY") throw IOException("电脑正在接收另一台手机")
        if (!result.startsWith("OK ") || result.length != 67) throw IOException("握手失败")
        return Target(target.host, pinned, result.substring(3))
    }

    fun exchange(message: String): String {
        socket.outputStream.write((message + "\n").toByteArray(Charsets.US_ASCII))
        val line = StringBuilder()
        while (line.length < 128) {
            val c = socket.inputStream.read()
            if (c == 10) return line.toString()
            if (c !in 32..126) break
            line.append(c.toChar())
        }
        throw IOException("电脑连接中断")
    }
    override fun close() = socket.close()
}
class PairingException : IOException("配对码无效或已过期，请重新配对")

class PacketWriter(key: String) {
    private val secret = SecretKeySpec(key.unhex(), "AES")
    private val cipher = Cipher.getInstance("AES/GCM/NoPadding")
    private val iv = ByteBuffer.allocate(12)
    private var sequence = 0L
    fun wrapInto(frame: ByteArray, out: ByteArray): Int {
        require(frame.size in 1..1275 && out.size >= frame.size + 24)
        iv.putLong(4, sequence++)
        cipher.init(Cipher.ENCRYPT_MODE, secret, GCMParameterSpec(128, iv.array()))
        iv.array().copyInto(out, 0, 4, 12)
        return 8 + cipher.doFinal(frame, 0, frame.size, out, 8)
    }
}

class PacketReader(key: String, private val opus: Boolean) {
    private val secret = SecretKeySpec(key.unhex(), "AES")
    private val cipher = Cipher.getInstance("AES/GCM/NoPadding")
    private val iv = ByteArray(12)

    // Authenticates and decrypts one UDP packet into out. Returns its sequence
    // number, or -1 when the length, key or tag does not match.
    fun open(packet: ByteArray, size: Int, out: ByteArray): Long {
        val payload = size - 24
        if (payload !in 1..1275 || (!opus && payload != FRAME_BYTES) || size > packet.size || out.size < payload) return -1
        val sequence = ByteBuffer.wrap(packet, 0, 8).long
        if (sequence < 0 || sequence >= Long.MAX_VALUE - 100) return -1
        return try {
            iv.fill(0)
            System.arraycopy(packet, 0, iv, 4, 8)
            cipher.init(Cipher.DECRYPT_MODE, secret, GCMParameterSpec(128, iv))
            if (cipher.doFinal(packet, 8, size - 8, out, 0) == payload) sequence else -1
        } catch (e: java.security.GeneralSecurityException) { -1 }
    }
}
