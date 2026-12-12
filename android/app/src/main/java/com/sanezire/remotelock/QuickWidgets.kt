package com.sanezire.remotelock

import android.app.PendingIntent
import android.appwidget.AppWidgetManager
import android.appwidget.AppWidgetProvider
import android.content.BroadcastReceiver
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.view.View
import android.widget.RemoteViews
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import java.text.DateFormat
import java.util.Date

/** Large home-screen widget: name, state and a lock or unlock button. */
class LaptopWidgetLarge : AppWidgetProvider() {
    override fun onUpdate(context: Context, manager: AppWidgetManager, ids: IntArray) {
        QuickWidgets.updateAll(context)
        QuickReceiver.refreshInBackground(context)
    }
}

/** Small home-screen widget: the state; tapping it locks or unlocks. */
class LaptopWidgetSmall : AppWidgetProvider() {
    override fun onUpdate(context: Context, manager: AppWidgetManager, ids: IntArray) {
        QuickWidgets.updateAll(context)
        QuickReceiver.refreshInBackground(context)
    }
}

object QuickWidgets {
    fun updateAll(context: Context) {
        val manager = AppWidgetManager.getInstance(context)
        val state = QuickLink.load(context)
        for (id in manager.getAppWidgetIds(ComponentName(context, LaptopWidgetLarge::class.java)))
            manager.updateAppWidget(id, large(context, state))
        for (id in manager.getAppWidgetIds(ComponentName(context, LaptopWidgetSmall::class.java)))
            manager.updateAppWidget(id, small(context, state))
    }

    private data class Look(val headline: String, val detail: String, val action: String?, val locked: Boolean)

    private fun look(s: QuickState): Look {
        val status = s.status
        return when {
            !s.linked -> Look("NOT LINKED", "Open the app to link", null, false)
            s.busy != null -> Look(s.busy, "Talking to the laptop", null, status?.locked == true)
            status == null -> Look("OFFLINE", s.error ?: "Can't reach it. Tap to retry", null, false)
            status.windowsLocked -> Look("WINDOWS", "Sign in on the laptop", null, true)
            status.locked -> Look("LOCKED", s.error ?: "Remote unlock ready", "UNLOCK", true)
            else -> Look("UNLOCKED", s.error ?: "Tap to lock", "LOCK", false)
        }
    }

    private fun age(s: QuickState) =
        if (s.checkedAt == 0L) "" else "as of " + DateFormat.getTimeInstance(DateFormat.SHORT).format(Date(s.checkedAt))

    private fun large(context: Context, s: QuickState): RemoteViews {
        val l = look(s)
        return RemoteViews(context.packageName, R.layout.widget_large).apply {
            setTextViewText(R.id.name, s.name.uppercase())
            setTextViewText(R.id.age, age(s))
            setTextViewText(R.id.headline, l.headline)
            setTextViewText(R.id.detail, l.detail)
            setImageViewResource(R.id.emblem, if (l.locked) R.drawable.widget_emblem_locked else R.drawable.widget_emblem_unlocked)
            setOnClickPendingIntent(R.id.root, tap(context, s, actionOnly = false))
            if (l.action == null) setViewVisibility(R.id.action, View.GONE)
            else {
                setViewVisibility(R.id.action, View.VISIBLE)
                setTextViewText(R.id.action, l.action)
                setInt(R.id.action, "setBackgroundResource",
                    if (l.action == "UNLOCK") R.drawable.widget_button_red else R.drawable.widget_button_dark)
                setOnClickPendingIntent(R.id.action, tap(context, s, actionOnly = true))
            }
        }
    }

    private fun small(context: Context, s: QuickState): RemoteViews {
        val l = look(s)
        return RemoteViews(context.packageName, R.layout.widget_small).apply {
            setTextViewText(R.id.headline, l.headline)
            setTextViewText(R.id.detail, if (l.action == "UNLOCK") "Tap to unlock" else l.detail)
            setTextViewText(R.id.age, age(s).removePrefix("as of "))
            setImageViewResource(R.id.marker, if (l.locked) R.drawable.widget_marker_red else R.drawable.widget_marker_white)
            setOnClickPendingIntent(R.id.root, tap(context, s, actionOnly = true))
        }
    }

    /** Unlock asks for the fingerprint first; lock goes straight out; anything else refreshes. */
    private fun tap(context: Context, s: QuickState, actionOnly: Boolean): PendingIntent {
        val status = s.status
        val flags = PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        return when {
            !s.linked -> PendingIntent.getActivity(context, 0, Intent(context, MainActivity::class.java), flags)
            actionOnly && status?.locked == true && !status.windowsLocked && s.busy == null ->
                PendingIntent.getActivity(context, 1, ConfirmUnlockActivity.intent(context), flags)
            actionOnly && status?.locked == false && s.busy == null ->
                PendingIntent.getBroadcast(context, 2, Intent(context, QuickReceiver::class.java).setAction(QuickReceiver.LOCK), flags)
            else -> PendingIntent.getBroadcast(context, 3, Intent(context, QuickReceiver::class.java).setAction(QuickReceiver.REFRESH), flags)
        }
    }
}

/** Runs lock and refresh from the widgets in the background. */
class QuickReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        val command = when (intent.action) { LOCK -> "lock"; REFRESH -> null; else -> return }
        val app = context.applicationContext
        intent.getIntExtra(NOTIFICATION, 0).takeIf { it != 0 }?.let { androidx.core.app.NotificationManagerCompat.from(app).cancel(it) }
        if (command == "lock") QuickLink.setBusy(app, "LOCKING…")
        val pending = goAsync()
        CoroutineScope(Dispatchers.IO).launch {
            try { QuickLink.run(app, command) } finally { pending.finish() }
        }
    }

    companion object {
        const val LOCK = "com.sanezire.remotelock.LOCK"
        const val REFRESH = "com.sanezire.remotelock.REFRESH"
        /** A notification to dismiss once the lock is sent (from an alert's "Lock it" button). */
        const val NOTIFICATION = "notification"

        fun refreshInBackground(context: Context) =
            context.sendBroadcast(Intent(context, QuickReceiver::class.java).setAction(REFRESH))
    }
}
