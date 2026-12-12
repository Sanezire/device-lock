package com.sanezire.remotelock

import android.content.Context
import android.content.Intent
import android.os.Bundle
import android.widget.Toast
import androidx.biometric.BiometricManager
import androidx.biometric.BiometricManager.Authenticators.BIOMETRIC_WEAK
import androidx.biometric.BiometricManager.Authenticators.DEVICE_CREDENTIAL
import androidx.biometric.BiometricPrompt
import androidx.core.content.ContextCompat
import androidx.fragment.app.FragmentActivity
import androidx.lifecycle.lifecycleScope
import kotlinx.coroutines.launch

/** Invisible screen behind the fingerprint prompt, opened by the widget and the tile to unlock. */
class ConfirmUnlockActivity : FragmentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        if (savedInstanceState != null) return
        val name = QuickLink.load(this).name
        val allowed = BIOMETRIC_WEAK or DEVICE_CREDENTIAL
        when (BiometricManager.from(this).canAuthenticate(allowed)) {
            BiometricManager.BIOMETRIC_SUCCESS -> {
                val callback = object : BiometricPrompt.AuthenticationCallback() {
                    override fun onAuthenticationSucceeded(result: BiometricPrompt.AuthenticationResult) = unlock()
                    override fun onAuthenticationError(errorCode: Int, errString: CharSequence) = finish()
                }
                BiometricPrompt(this, ContextCompat.getMainExecutor(this), callback).authenticate(
                    BiometricPrompt.PromptInfo.Builder()
                        .setTitle("Unlock $name")
                        .setSubtitle("Iraac's Lock")
                        .setAllowedAuthenticators(allowed)
                        .build(),
                )
            }
            BiometricManager.BIOMETRIC_ERROR_NONE_ENROLLED -> unlock() // no screen lock set up: nothing to ask for
            else -> {
                Toast.makeText(this, "This phone can't confirm it's you. Check its screen lock settings.", Toast.LENGTH_LONG).show()
                finish()
            }
        }
    }

    private fun unlock() {
        QuickLink.setBusy(this, "UNLOCKING…")
        lifecycleScope.launch {
            val error = QuickLink.run(applicationContext, "unlock")
            Toast.makeText(applicationContext, error ?: "Laptop unlocked", Toast.LENGTH_SHORT).show()
            finish()
        }
    }

    companion object {
        fun intent(context: Context) = Intent(context, ConfirmUnlockActivity::class.java)
            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_NO_ANIMATION)
    }
}
