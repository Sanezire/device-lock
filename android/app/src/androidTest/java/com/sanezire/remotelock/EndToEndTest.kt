package com.sanezire.remotelock

import android.graphics.Bitmap
import android.util.Base64
import androidx.compose.ui.test.ExperimentalTestApi
import androidx.compose.ui.test.hasText
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import org.junit.Assume.assumeTrue
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import java.io.File

/** Real app, real Keystore key, real server: pair, unlock and lock. */
@OptIn(ExperimentalTestApi::class)
@RunWith(AndroidJUnit4::class)
class EndToEndTest {
    @get:Rule val compose = createAndroidComposeRule<MainActivity>()

    @Test fun pairUnlockLock() {
        val encoded = InstrumentationRegistry.getArguments().getString("pairing")
        assumeTrue("no server given", encoded != null)
        val code = String(Base64.decode(encoded, Base64.DEFAULT)).trim()

        compose.onNodeWithText("Pair your laptop").assertExists()
        shot("1-pairing")
        compose.activity.runOnUiThread { compose.activity.model.pair(code) }

        compose.waitUntilAtLeastOneExists(hasText("Locked"), 30_000)
        shot("2-locked")

        // A CI emulator has no screen lock, so no identity prompt appears.
        compose.onNodeWithText("Unlock laptop").performClick()
        compose.waitUntilAtLeastOneExists(hasText("Unlocked"), 15_000)
        shot("3-unlocked")

        compose.onNodeWithText("Lock laptop").performClick()
        compose.waitUntilAtLeastOneExists(hasText("Locked"), 15_000)
    }

    private fun shot(name: String) {
        compose.waitForIdle()
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        val bitmap = instrumentation.uiAutomation.takeScreenshot() ?: return
        File(instrumentation.targetContext.filesDir, "$name.png").outputStream().use {
            bitmap.compress(Bitmap.CompressFormat.PNG, 100, it)
        }
    }
}
