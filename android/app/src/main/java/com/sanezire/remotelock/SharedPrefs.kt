package com.sanezire.remotelock

import android.content.Context
import android.content.SharedPreferences

/**
 * Settings shared between the app and the alert connection, which runs in its own process (so closing the app
 * doesn't stop it). Multi-process mode makes each process re-read the file when the other has changed it.
 */
@Suppress("DEPRECATION")
fun Context.sharedPrefs(name: String): SharedPreferences = getSharedPreferences(name, Context.MODE_PRIVATE or Context.MODE_MULTI_PROCESS)
