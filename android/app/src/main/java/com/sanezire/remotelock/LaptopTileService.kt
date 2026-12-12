package com.sanezire.remotelock

import android.annotation.SuppressLint
import android.app.PendingIntent
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.graphics.drawable.Icon
import android.os.Build
import android.service.quicksettings.Tile
import android.service.quicksettings.TileService
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch

/** Quick-settings tile: shows the laptop's state; tap to lock, or to unlock after the fingerprint. */
class LaptopTileService : TileService() {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main)
    private var checking = false

    override fun onStartListening() {
        draw()
        if (checking) return
        checking = true
        scope.launch {
            QuickLink.run(applicationContext, null)
            checking = false
            draw()
        }
    }

    override fun onClick() {
        val s = QuickLink.load(this)
        val status = s.status
        when {
            !s.linked -> open(Intent(this, MainActivity::class.java))
            status?.locked == true && !status.windowsLocked -> open(ConfirmUnlockActivity.intent(this))
            status?.locked == false -> {
                QuickLink.setBusy(this, "LOCKING…")
                draw()
                scope.launch { QuickLink.run(applicationContext, "lock"); draw() }
            }
            else -> onStartListening()
        }
    }

    // The Intent form is only used below Android 14, where it is the only one available.
    @SuppressLint("StartActivityAndCollapseDeprecated")
    private fun open(intent: Intent) {
        intent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        if (Build.VERSION.SDK_INT >= 34) {
            startActivityAndCollapse(PendingIntent.getActivity(this, 0, intent, PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT))
        } else {
            @Suppress("DEPRECATION")
            startActivityAndCollapse(intent)
        }
    }

    private fun draw() {
        val tile = qsTile ?: return
        val s = QuickLink.load(this)
        val status = s.status
        tile.label = "Laptop"
        val (state, text, locked) = when {
            !s.linked -> Triple(Tile.STATE_UNAVAILABLE, "Not linked", true)
            s.busy != null -> Triple(Tile.STATE_ACTIVE, s.busy.lowercase().replaceFirstChar { it.uppercase() }, true)
            status == null -> Triple(Tile.STATE_INACTIVE, "Can't reach it · tap to retry", true)
            status.windowsLocked -> Triple(Tile.STATE_ACTIVE, "Windows locked", true)
            status.locked -> Triple(Tile.STATE_ACTIVE, "Locked · tap to unlock", true)
            else -> Triple(Tile.STATE_INACTIVE, "Unlocked · tap to lock", false)
        }
        tile.state = state
        tile.icon = Icon.createWithResource(this, if (locked) R.drawable.ic_tile_locked else R.drawable.ic_tile_unlocked)
        if (Build.VERSION.SDK_INT >= 29) tile.subtitle = text else tile.label = "Laptop: $text"
        tile.contentDescription = "Laptop, $text"
        tile.updateTile()
    }

    override fun onDestroy() {
        scope.cancel()
        super.onDestroy()
    }

    companion object {
        fun refresh(context: Context) {
            try { TileService.requestListeningState(context, ComponentName(context, LaptopTileService::class.java)) }
            catch (_: Exception) { /* the tile isn't added, or the system refused */ }
        }
    }
}
