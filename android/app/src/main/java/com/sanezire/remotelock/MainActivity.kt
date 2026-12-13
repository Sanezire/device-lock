package com.sanezire.remotelock

import android.Manifest
import android.content.pm.PackageManager
import android.os.Bundle
import androidx.activity.result.contract.ActivityResultContracts
import androidx.activity.compose.setContent
import androidx.activity.SystemBarStyle
import androidx.activity.compose.BackHandler
import androidx.activity.enableEdgeToEdge
import androidx.activity.viewModels
import androidx.biometric.BiometricManager
import androidx.biometric.BiometricManager.Authenticators.BIOMETRIC_WEAK
import androidx.biometric.BiometricManager.Authenticators.DEVICE_CREDENTIAL
import androidx.biometric.BiometricPrompt
import androidx.compose.runtime.getValue
import androidx.core.content.ContextCompat
import androidx.fragment.app.FragmentActivity
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.journeyapps.barcodescanner.ScanContract
import com.journeyapps.barcodescanner.ScanOptions
import com.sanezire.remotelock.ui.ActivityScreen
import com.sanezire.remotelock.ui.AlertsScreen
import com.sanezire.remotelock.ui.CallScreen
import com.sanezire.remotelock.ui.NoteScreen
import com.sanezire.remotelock.ui.FilesScreen
import com.sanezire.remotelock.ui.MediaScreen
import com.sanezire.remotelock.ui.ScreenshotScreen
import androidx.lifecycle.lifecycleScope
import kotlinx.coroutines.launch
import android.content.Intent
import android.net.Uri
import androidx.core.content.IntentCompat
import com.sanezire.remotelock.ui.PhotoScreen
import com.sanezire.remotelock.ui.Dashboard
import com.sanezire.remotelock.ui.RemoteLockTheme
import com.sanezire.remotelock.ui.SettingsScreen

class MainActivity : FragmentActivity() {
    val model: LockViewModel by viewModels()

    private var afterMicrophone: (() -> Unit)? = null
    private val microphone = registerForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
        if (granted) afterMicrophone?.invoke()
        else model.showMessage("Live view needs the microphone so you can talk to the laptop.")
        afterMicrophone = null
    }

    private fun withMicrophone(then: () -> Unit) {
        if (ContextCompat.checkSelfPermission(this, Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED) then()
        else { afterMicrophone = then; microphone.launch(Manifest.permission.RECORD_AUDIO) }
    }

    private val picker = registerForActivityResult(ActivityResultContracts.OpenMultipleDocuments()) { uris ->
        model.addFiles(uris)
    }

    /** Share → Iraac's Lock from another app. */
    private fun takeShared(intent: Intent?) {
        val uris = when (intent?.action) {
            Intent.ACTION_SEND -> listOfNotNull(IntentCompat.getParcelableExtra(intent, Intent.EXTRA_STREAM, Uri::class.java))
            Intent.ACTION_SEND_MULTIPLE ->
                IntentCompat.getParcelableArrayListExtra(intent, Intent.EXTRA_STREAM, Uri::class.java).orEmpty()
            else -> return
        }
        if (uris.isEmpty()) model.showMessage("Only files can be sent to the laptop.") else model.addFiles(uris)
        intent?.action = null
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        setIntent(intent)
        takeShared(intent)
    }

    private val scanner = registerForActivityResult(ScanContract()) { result ->
        result.contents?.let(model::pair)
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge(
            statusBarStyle = SystemBarStyle.dark(android.graphics.Color.TRANSPARENT),
            navigationBarStyle = SystemBarStyle.dark(android.graphics.Color.TRANSPARENT),
        )
        if (savedInstanceState == null) takeShared(intent)
        setContent {
            val state by model.state.collectAsStateWithLifecycle()
            RemoteLockTheme {
                if (state.call != null) {
                    BackHandler(onBack = { model.endCall() })
                    CallScreen(
                        state = state,
                        controller = model.callVideo,
                        onEnd = { model.endCall() },
                        onMute = model::toggleMute,
                        onSpeaker = model::toggleSpeaker,
                        onView = model::showScreen,
                        onControl = { confirmIdentity("Control the laptop", model::startControl) },
                        onStopControl = model::stopControl,
                        onInput = model::sendInput,
                        onSendMessage = model::sendMessage,
                        onSoundOn = model::soundOn,
                    )
                } else if (state.showAlerts && state.laptop != null) {
                    BackHandler(onBack = model::closeAlerts)
                    AlertsScreen(state = state, onBack = model::closeAlerts, onChange = ::changeAlert)
                } else if (state.showActivity && state.laptop != null && state.viewingPhoto != null) {
                    BackHandler(onBack = { model.viewPhoto(null) })
                    PhotoScreen(state = state, onBack = { model.viewPhoto(null) }, onSave = model::savePhoto, onDelete = model::deletePhoto)
                } else if (state.showActivity && state.laptop != null) {
                    BackHandler(onBack = model::closeActivity)
                    ActivityScreen(state = state, onBack = model::closeActivity, onPhoto = model::viewPhoto)
                } else if (state.shot != null && state.laptop != null) {
                    BackHandler(onBack = model::closeScreenshot)
                    ScreenshotScreen(
                        state = state,
                        onBack = model::closeScreenshot,
                        onAgain = model::openScreenshot,
                        onSave = { lifecycleScope.launch { model.saveScreenshot() } },
                        onShare = {
                            lifecycleScope.launch {
                                val uri = model.saveScreenshot() ?: return@launch
                                val send = Intent(Intent.ACTION_SEND).setType("image/jpeg").putExtra(Intent.EXTRA_STREAM, uri)
                                    .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
                                startActivity(Intent.createChooser(send, "Share screenshot"))
                            }
                        },
                    )
                } else if (state.showMedia && state.laptop != null) {
                    BackHandler(onBack = model::closeMedia)
                    MediaScreen(
                        state = state,
                        onBack = model::closeMedia,
                        onControl = model::mediaControl,
                        onVolume = { level -> model.mediaVolume(level = level) },
                        onStep = { change -> model.mediaVolume(change = change) },
                        onMute = { mute -> model.mediaVolume(mute = mute) },
                    )
                } else if (state.showFiles && state.laptop != null) {
                    BackHandler(onBack = model::closeFiles)
                    FilesScreen(
                        state = state,
                        onBack = model::closeFiles,
                        onAdd = { picker.launch(arrayOf("*/*")) },
                        onRemove = model::removeFile,
                        onSend = model::sendFiles,
                        onCancel = model::cancelFiles,
                        onTab = { tab ->
                            if (tab == 1 && !state.remoteAllowed) confirmIdentity("See the laptop's files") { model.allowRemote(); model.selectFilesTab(1) }
                            else model.selectFilesTab(tab)
                        },
                        onBrowse = model::browse,
                        onDownload = model::download,
                    )
                } else if (state.showNote && state.laptop != null) {
                    BackHandler(onBack = model::closeNote)
                    NoteScreen(state = state, onBack = model::closeNote, onSend = model::sendMessage, onClear = model::clearNote)
                } else if (state.showSettings && state.laptop != null) {
                    BackHandler(onBack = model::closeSettings)
                    SettingsScreen(
                        state = state,
                        onBack = model::closeSettings,
                        onChange = model::changeSettings,
                        onRemovePhone = model::removePhone,
                    )
                } else {
                    Dashboard(
                        state = state,
                        onScan = ::scan,
                        onUnlock = { confirmIdentity("Unlock laptop") { model.send("unlock") } },
                        onLock = { model.send("lock") },
                        onForget = model::forget,
                        onSettings = { confirmIdentity("Open laptop settings", model::openSettings) },
                        onLiveView = { confirmIdentity("Start live view") { withMicrophone(model::startCall) } },
                        onActivity = { confirmIdentity("See laptop activity", model::openActivity) },
                        onNote = model::openNote,
                        onPower = { action ->
                            val title = when (action) { "sleep" -> "Put the laptop to sleep"; "restart" -> "Restart the laptop"; else -> "Shut down the laptop" }
                            confirmIdentity(title) { model.power(action) }
                        },
                        onWake = model::wake,
                        onAlerts = model::openAlerts,
                        onFiles = model::openFiles,
                        onFind = model::findLaptop,
                        onStopAlarm = model::stopAlarm,
                        onMedia = model::openMedia,
                        onScreenshot = { confirmIdentity("Take a screenshot") { model.openScreenshot() } },
                    )
                }
            }
        }
    }

    override fun onStart() {
        super.onStart()
        model.onVisible()
    }

    override fun onStop() {
        super.onStop()
        if (!isChangingConfigurations) model.onHidden()
    }

    private val notifications = registerForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
        if (!granted) model.showMessage("Alerts need permission to show notifications. You can allow it in the phone's app settings.")
    }

    /** Alerts need the background connection, and (Android 13+) permission to notify. */
    private fun changeAlert(key: String, on: Boolean) {
        val prefs = AlertPrefs(this)
        if (key == "background") {
            prefs.background = on
            if (!on) AlertPrefs.ALL.forEach { prefs.set(it, false) }
        } else {
            prefs.set(key, on)
            if (on) prefs.background = true
        }
        if (on && android.os.Build.VERSION.SDK_INT >= 33 &&
            ContextCompat.checkSelfPermission(this, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
        ) notifications.launch(Manifest.permission.POST_NOTIFICATIONS)
        AlertService.sync(this)
    }

    private fun scan() {
        scanner.launch(
            ScanOptions()
                .setDesiredBarcodeFormats(ScanOptions.QR_CODE)
                .setPrompt("Point at the code on your laptop")
                .setBeepEnabled(false)
                .setOrientationLocked(false),
        )
    }

    /** Whoever holds the phone must prove it is theirs before it can unlock or change the laptop. */
    private fun confirmIdentity(title: String, then: () -> Unit) {
        val allowed = BIOMETRIC_WEAK or DEVICE_CREDENTIAL
        when (BiometricManager.from(this).canAuthenticate(allowed)) {
            BiometricManager.BIOMETRIC_SUCCESS -> {
                val callback = object : BiometricPrompt.AuthenticationCallback() {
                    override fun onAuthenticationSucceeded(result: BiometricPrompt.AuthenticationResult) = then()
                }
                BiometricPrompt(this, ContextCompat.getMainExecutor(this), callback).authenticate(
                    BiometricPrompt.PromptInfo.Builder()
                        .setTitle(title)
                        .setAllowedAuthenticators(allowed)
                        .build(),
                )
            }
            // No screen lock is set up on this phone, so there is nothing to ask for.
            BiometricManager.BIOMETRIC_ERROR_NONE_ENROLLED -> then()
            else -> model.showMessage("This phone can't confirm it's you. Check its screen lock settings.")
        }
    }
}
