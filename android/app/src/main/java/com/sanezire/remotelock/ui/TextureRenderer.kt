package com.sanezire.remotelock.ui

import android.content.Context
import android.graphics.SurfaceTexture
import android.view.TextureView
import org.webrtc.EglBase
import org.webrtc.EglRenderer
import org.webrtc.GlRectDrawer
import org.webrtc.VideoFrame
import org.webrtc.VideoSink
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit

/**
 * Draws the laptop's video into a TextureView, which (unlike a SurfaceView) can be zoomed, moved and clipped
 * like any other view. The frame fills the view, so the view is sized to the video's shape.
 */
class TextureRenderer(context: Context) : TextureView(context), TextureView.SurfaceTextureListener, VideoSink {
    private val renderer = EglRenderer("laptop-video")
    private var width = 0
    private var height = 0

    /** Called on the main thread when the video's size changes. */
    var onFrameSize: ((Int, Int) -> Unit)? = null

    fun init(shared: EglBase.Context) {
        renderer.init(shared, EglBase.CONFIG_PLAIN, GlRectDrawer())
        surfaceTextureListener = this
        if (isAvailable) surfaceTexture?.let(renderer::createEglSurface)
    }

    override fun onFrame(frame: VideoFrame) {
        val w = frame.rotatedWidth
        val h = frame.rotatedHeight
        if (w != width || h != height) {
            width = w
            height = h
            post { onFrameSize?.invoke(w, h) }
        }
        renderer.onFrame(frame)
    }

    override fun onSurfaceTextureAvailable(surface: SurfaceTexture, w: Int, h: Int) = renderer.createEglSurface(surface)

    override fun onSurfaceTextureSizeChanged(surface: SurfaceTexture, w: Int, h: Int) {}

    override fun onSurfaceTextureDestroyed(surface: SurfaceTexture): Boolean {
        val done = CountDownLatch(1)
        renderer.releaseEglSurface { done.countDown() }
        done.await(1, TimeUnit.SECONDS)
        return true
    }

    override fun onSurfaceTextureUpdated(surface: SurfaceTexture) {}

    fun release() = renderer.release()
}
