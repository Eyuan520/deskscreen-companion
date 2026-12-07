package com.deskscreen.companion.reminder

import android.app.Notification
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.os.IBinder
import androidx.core.app.NotificationCompat
import androidx.core.content.ContextCompat
import com.deskscreen.companion.MainActivity
import com.deskscreen.companion.R

/**
 * 计时与喝水提醒运行期间的前台服务：让进程在息屏和后台时仍能按期触发提醒。
 * 仅在有计时运行或喝水提醒开启时启动，避免长期占用通知栏。
 */
class ReminderKeepAliveService : Service() {
    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        startForeground(KEEP_ALIVE_ID, buildNotification())
        return START_STICKY
    }

    private fun buildNotification(): Notification {
        val intent = Intent(this, MainActivity::class.java).apply {
            flags = Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP
        }
        val pending = PendingIntent.getActivity(
            this,
            0,
            intent,
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )
        return NotificationCompat.Builder(this, CHANNEL_KEEP_ALIVE)
            .setSmallIcon(R.drawable.ic_notification)
            .setContentTitle("伴屏运行中")
            .setContentText("计时与提醒在后台保持可用")
            .setOngoing(true)
            .setSilent(true)
            .setPriority(NotificationCompat.PRIORITY_LOW)
            .setContentIntent(pending)
            .build()
    }

    companion object {
        const val CHANNEL_KEEP_ALIVE = "keep_alive"
        private const val KEEP_ALIVE_ID = 1001

        fun update(context: Context, active: Boolean) {
            val intent = Intent(context, ReminderKeepAliveService::class.java)
            if (active) {
                runCatching { ContextCompat.startForegroundService(context, intent) }
            } else {
                runCatching { context.stopService(intent) }
            }
        }
    }
}
