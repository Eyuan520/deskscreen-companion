package com.deskscreen.companion

import android.app.Activity
import android.app.Application
import android.os.Bundle
import com.deskscreen.companion.reminder.ReminderAlerter
import com.deskscreen.companion.reminder.ReminderQueue

class CompanionApplication : Application() {
    val reminders = ReminderQueue()

    private var startedActivities = 0

    override fun onCreate() {
        super.onCreate()
        ReminderAlerter.ensureChannels(this)
        registerActivityLifecycleCallbacks(object : ActivityLifecycleCallbacks {
            override fun onActivityCreated(activity: Activity, savedInstanceState: Bundle?) = Unit

            override fun onActivityStarted(activity: Activity) {
                startedActivities += 1
            }

            override fun onActivityResumed(activity: Activity) = Unit

            override fun onActivityPaused(activity: Activity) = Unit

            override fun onActivityStopped(activity: Activity) {
                startedActivities = (startedActivities - 1).coerceAtLeast(0)
            }

            override fun onActivitySaveInstanceState(activity: Activity, outState: Bundle) = Unit

            override fun onActivityDestroyed(activity: Activity) = Unit
        })
        ReminderAlerter(this, reminders) { startedActivities > 0 }.start()
    }
}
