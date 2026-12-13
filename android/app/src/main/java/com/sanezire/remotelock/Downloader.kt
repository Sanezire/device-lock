package com.sanezire.remotelock

import android.content.ContentValues
import android.content.Context
import android.net.Uri
import android.os.Build
import android.os.Environment
import android.provider.MediaStore
import java.io.File
import java.io.OutputStream
import java.security.MessageDigest

/** A file coming from the laptop, by "root/path". */
data class DownloadState(
    val key: String, val name: String, val size: Long, val received: Long = 0,
    val saved: Boolean = false, val error: String? = null,
)

/**
 * Saves a file from the laptop into Downloads › Iraac's Lock as its pieces arrive (on the connection's thread, so a
 * slow phone slows the laptop down rather than filling memory). It only appears once complete and matching the
 * laptop's checksum; anything else is deleted.
 */
class Downloader(private val context: Context, private val onChange: (DownloadState) -> Unit) {
    private class Active(val key: String, var name: String) {
        var id: String? = null
        var size = 0L
        var received = 0L
        val digest: MessageDigest = MessageDigest.getInstance("SHA-256")
        var out: OutputStream? = null
        var uri: Uri? = null
        var file: File? = null
        var shownAt = 0L
    }

    private var active: Active? = null

    val busyKey: String? @Synchronized get() = active?.key

    /** Before asking for the file: anything unfinished is dropped. */
    @Synchronized
    fun begin(key: String, name: String) {
        active?.let { discard(it, "Stopped for another file.") }
        active = Active(key, name)
        onChange(DownloadState(key, name, 0))
    }

    @Synchronized
    fun started(id: String, name: String, size: Long) {
        val a = active ?: return
        if (a.id != null) return
        a.id = id
        a.name = name
        a.size = size
        try {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                val values = ContentValues().apply {
                    put(MediaStore.Downloads.DISPLAY_NAME, name)
                    put(MediaStore.Downloads.RELATIVE_PATH, "${Environment.DIRECTORY_DOWNLOADS}/Iraac's Lock")
                    put(MediaStore.Downloads.IS_PENDING, 1)
                }
                val uri = context.contentResolver.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, values)
                    ?: throw java.io.IOException("no space")
                a.uri = uri
                a.out = context.contentResolver.openOutputStream(uri)
            } else {
                val folder = File(context.getExternalFilesDir(Environment.DIRECTORY_DOWNLOADS), "Iraac's Lock").apply { mkdirs() }
                val file = File(folder, "$name.part")
                a.file = file
                a.out = file.outputStream()
            }
            onChange(DownloadState(a.key, name, size))
        } catch (e: Exception) {
            discard(a, "The phone couldn't save the file. It may be out of space.")
        }
    }

    /** Called on the connection's thread for every piece. */
    @Synchronized
    fun data(id: String, offset: Long, bytes: ByteArray): Boolean {
        val a = active ?: return false
        if (a.id != id) return false
        if (offset != a.received) { discard(a, "Part of the file went missing. Try again."); return true }
        try {
            a.out?.write(bytes)
            a.digest.update(bytes)
            a.received += bytes.size
        } catch (e: Exception) {
            discard(a, "The phone couldn't save the file. It may be out of space.")
            return true
        }
        val now = System.currentTimeMillis()
        if (now - a.shownAt > 200) {
            a.shownAt = now
            onChange(DownloadState(a.key, a.name, a.size, a.received))
        }
        return true
    }

    @Synchronized
    fun done(id: String, sha256: String) {
        val a = active ?: return
        if (a.id != id) return
        try { a.out?.close() } catch (_: Exception) {}
        a.out = null
        val ok = a.received == a.size && a.digest.digest().joinToString("") { "%02x".format(it) } == sha256.lowercase()
        if (!ok) { discard(a, "The file was damaged on the way. Try again."); return }
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            a.uri?.let { context.contentResolver.update(it, ContentValues().apply { put(MediaStore.Downloads.IS_PENDING, 0) }, null, null) }
        } else {
            a.file?.let { it.renameTo(File(it.parentFile, a.name)) }
        }
        active = null
        onChange(DownloadState(a.key, a.name, a.size, a.received, saved = true))
    }

    /** The laptop couldn't send it, or the connection dropped ([id] null: whatever is running). */
    @Synchronized
    fun fail(id: String?, error: String) {
        val a = active ?: return
        if (id != null && a.id != id) return
        discard(a, error)
    }

    private fun discard(a: Active, error: String?) {
        try { a.out?.close() } catch (_: Exception) {}
        a.uri?.let { runCatching { context.contentResolver.delete(it, null, null) } }
        a.file?.delete()
        if (active === a) active = null
        if (error != null) onChange(DownloadState(a.key, a.name, a.size, a.received, error = error))
    }
}
