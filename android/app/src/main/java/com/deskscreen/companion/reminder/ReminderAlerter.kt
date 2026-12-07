package com.deskscreen.companion.reminder

import android.Manifest
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.media.RingtoneManager
import android.os.VibrationEffect
import android.os.VibratorManager
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import androidx.core.content.ContextCompat
import com.deskscreen.companion.MainActivity
import com.deskscreen.companion.R
import com.deskscreen.companion.tools.ToolSettingsStore
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.launch

/**
 * 把提醒队列的新增批次转成系统级提醒：提示音、振动，以及后台/息屏时的系统通知。
 * 应用内横幅由 [com.deskscreen.companion.ui.reminder.ReminderBannerLayer] 负责。
 */
class ReminderAlerter(
    private val context: Context,
    private val reminders: ReminderQueue,
    private val isAppInForeground: () -> Boolean,
) {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private val settingsStore = ToolSettingsStore(context)
    private var lastBatchId = -1L
    private var lastTotalCount = 0

    fun start() {
        scope.launch {
            reminders.state.collect { batch ->
                if (batch == null) {
                    lastBatchId = -1L
                    lastTotalCount = 0
                    return@collect
                }
                if (batch.id == lastBatchId && batch.totalCount <= lastTotalCount) {
                    return@collect
                }
                lastBatchId = batch.id
                lastTotalCount = batch.totalCount
                alert(batch)
            }
        }
    }

    private fun alert(batch: ReminderBatch) {
        val settings = settingsStore.load()
        if (settings.reminderSoundEnabled) {
            playSound()
        }
        if (settings.reminderVibrationEnabled) {
            vibrate()
        }
        if (settings.systemNotificationEnabled && !isAppInForeground()) {
            postNotification(batch)
        }
    }

    private fun playSound() {
        val uri = RingtoneManager.getDefaultUri(RingtoneManager.TYPE_NOTIFICATION) ?: return
        runCatching { RingtoneManager.getRingtone(context, uri)?.play() }
    }

    private fun vibrate() {
        val vibrator = (context.getSystemService(Context.VIBRATOR_MANAGER_SERVICE) as? VibratorManager)
            ?.defaultVibrator
            ?: return
        runCatching {
            vibrator.vibrate(VibrationEffect.createWaveform(longArrayOf(0, 180, 120, 180), -1))
        }
    }

    private fun postNotification(batch: ReminderBatch) {
        val granted = ContextCompat.checkSelfPermission(
            context,
            Manifest.permission.POST_NOTIFICATIONS,
        ) == PackageManager.PERMISSION_GRANTED
        if (!granted) {
            return
        }

        val single = batch.totalCount == 1
        val first = batch.items.first()
        val title = if (single) first.title else "${batch.totalCount} 条提醒"
        val text = when {
            single -> first.detail.ifBlank { "点击查看" }
            else -> batch.items.joinToString(" · ") { it.title }
        }
        val intent = Intent(context, MainActivity::class.java).apply {
            flags = Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP
        }
        val pending = PendingIntent.getActivity(
            context,
            0,
            intent,
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )
        val notification = NotificationCompat.Builder(context, CHANNEL_REMINDERS)
            .setSmallIcon(R.drawable.ic_notification)
            .setContentTitle(title)
            .setContentText(text)
            .setAutoCancel(true)
            .setPriority(NotificationCompat.PRIORITY_HIGH)
            .setCategory(NotificationCompat.CATEGORY_REMINDER)
            .setContentIntent(pending)
            .build()
        runCatching { NotificationManagerCompat.from(context).notify(NOTIFICATION_ID, notification) }
    }

    companion object {
        const val CHANNEL_REMINDERS = "reminders"
        private const val NOTIFICATION_ID = 2001

        fun ensureChannels(context: Context) {
            val manager = context.getSystemService(NotificationManager::class.java) ?: return
            manager.createNotificationChannel(
                NotificationChannel(
                    CHANNEL_REMINDERS,
                    "提醒",
                    NotificationManager.IMPORTANCE_HIGH,
                ).apply {
                    description = "番茄钟、倒计时、喝水与 Agent 任务提醒"
                },
            )
            manager.createNotificationChannel(
                NotificationChannel(
                    ReminderKeepAliveService.CHANNEL_KEEP_ALIVE,
                    "后台运行",
                    NotificationManager.IMPORTANCE_LOW,
                ).apply {
                    description = "保持计时与提醒在后台可用"
                    setShowBadge(false)
                },
            )
        }
    }
}
