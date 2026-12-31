package dev.audiobridge

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Handler
import android.os.Looper
import android.util.Log
import rikka.shizuku.Shizuku
import java.io.File

// Opt in for a single in-place debug upgrade from an authorized development
// device. No boot receiver, exported command or automatic resume on normal installs.
class ResumeDebugStream : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        if (intent.action != Intent.ACTION_MY_PACKAGE_REPLACED) return
        val marker = File(context.cacheDir, "resume-stream-once")
        val age = System.currentTimeMillis() - marker.lastModified()
        if (!marker.delete() || age !in 0..90_000 || context.saved() == null) return
        val mode = context.preferences().getString("mode", "fast")?.takeIf { it in modes } ?: return
        val pending = goAsync()
        val handler = Handler(Looper.getMainLooper())
        val start = System.currentTimeMillis()
        handler.post(object : Runnable {
            override fun run() {
                if (!Shizuku.pingBinder() && System.currentTimeMillis() - start < 4000) {
                    handler.postDelayed(this, 100)
                    return
                }
                try {
                    if (Shizuku.pingBinder() && Shizuku.checkSelfPermission() == PackageManager.PERMISSION_GRANTED)
                        context.startForegroundService(Intent(context, BridgeService::class.java).putExtra("mode", mode))
                } catch (e: Exception) {
                    Log.w("AudioBridge", "Could not resume debug stream", e)
                } finally { pending.finish() }
            }
        })
    }
}
