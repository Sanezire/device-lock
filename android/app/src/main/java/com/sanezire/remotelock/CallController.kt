package com.sanezire.remotelock

import android.content.Context
import android.media.AudioManager
import android.os.Handler
import android.os.Looper
import org.json.JSONObject
import org.webrtc.AudioSource
import org.webrtc.AudioTrack
import org.webrtc.DataChannel
import org.webrtc.DefaultVideoDecoderFactory
import org.webrtc.DefaultVideoEncoderFactory
import org.webrtc.EglBase
import org.webrtc.IceCandidate
import org.webrtc.MediaConstraints
import org.webrtc.MediaStream
import org.webrtc.MediaStreamTrack
import org.webrtc.PeerConnection
import org.webrtc.PeerConnectionFactory
import org.webrtc.RtpReceiver
import org.webrtc.RtpTransceiver
import org.webrtc.SdpObserver
import org.webrtc.SessionDescription
import org.webrtc.VideoSink
import org.webrtc.VideoTrack
import org.webrtc.audio.JavaAudioDeviceModule

/**
 * The phone end of live view and talk: receives the laptop's video and audio, sends only the microphone.
 * Callbacks arrive on the main thread.
 */
class CallController(
    private val context: Context,
    private val listener: Listener,
) {
    interface Listener {
        fun onOffer(sdp: String)
        fun onIceCandidate(json: String)
        fun onConnected()
        fun onFailed(reason: String)
        /** The connection dropped after it was working (network change, Wi-Fi hiccup). */
        fun onDropped() {}
        fun onLaptopLevel(level: Float)
        /** [off] when another call (Messenger, a phone call…) has the phone's audio, so live view has no sound. */
        fun onSoundOff(off: Boolean) {}
        /** A message from the laptop on the control link (started, stopped, focus). */
        fun onControlMessage(message: JSONObject) {}
    }

    val egl: EglBase = EglBase.create()
    private val main = Handler(Looper.getMainLooper())
    private val audio = context.getSystemService(AudioManager::class.java)
    private val factory: PeerConnectionFactory
    private var pc: PeerConnection? = null
    private var micSource: AudioSource? = null
    private var mic: AudioTrack? = null
    private var video: VideoTrack? = null
    private var sink: VideoSink? = null
    private var offerSent = false
    private var answered = false
    private val pending = mutableListOf<IceCandidate>()
    private var previousMode = AudioManager.MODE_NORMAL
    private val adm: JavaAudioDeviceModule
    /** Another app's call has the audio: ours stays silent and leaves the phone's audio settings alone. */
    private var soundOff = false
    private var ownsAudio = false
    private var userMuted = false
    private var speakerOn = true
    private val focusRequest = android.media.AudioFocusRequest.Builder(AudioManager.AUDIOFOCUS_GAIN_TRANSIENT)
        .setAudioAttributes(android.media.AudioAttributes.Builder()
            .setUsage(android.media.AudioAttributes.USAGE_VOICE_COMMUNICATION)
            .setContentType(android.media.AudioAttributes.CONTENT_TYPE_SPEECH).build())
        .setOnAudioFocusChangeListener({ change ->
            when (change) {
                // Another call started (or a phone call came in): step aside instead of fighting over the speaker.
                AudioManager.AUDIOFOCUS_LOSS, AudioManager.AUDIOFOCUS_LOSS_TRANSIENT -> if (!closed) { releaseAudio(); setSoundOff(true) }
            }
        }, Handler(Looper.getMainLooper()))
        .build()
    private var closed = false
    private var control: DataChannel? = null
    private var wasConnected = false
    private val dropCheck = Runnable {
        if (!closed && pc?.connectionState() == PeerConnection.PeerConnectionState.DISCONNECTED) listener.onDropped()
    }

    init {
        ensureInitialized(context)
        adm = JavaAudioDeviceModule.builder(context)
            .setUseHardwareAcousticEchoCanceler(true)
            .setUseHardwareNoiseSuppressor(true)
            .createAudioDeviceModule()
        factory = PeerConnectionFactory.builder()
            .setAudioDeviceModule(adm)
            .setVideoDecoderFactory(DefaultVideoDecoderFactory(egl.eglBaseContext))
            .setVideoEncoderFactory(DefaultVideoEncoderFactory(egl.eglBaseContext, true, true))
            .createPeerConnectionFactory()
    }

    /** True while another app (or the phone itself) is in a call. */
    private fun otherCallActive() = audio.mode == AudioManager.MODE_IN_CALL || audio.mode == AudioManager.MODE_IN_COMMUNICATION

    /**
     * Takes the phone's audio for live view, unless another call has it. Forcing call mode and the loudspeaker in the
     * middle of someone else's call moved that call onto the loudspeaker and made it howl.
     */
    private fun takeAudio(): Boolean {
        if (ownsAudio) return true
        if (otherCallActive()) return false
        if (audio.requestAudioFocus(focusRequest) != AudioManager.AUDIOFOCUS_REQUEST_GRANTED) return false
        @Suppress("DEPRECATION")
        run {
            previousMode = audio.mode
            audio.mode = AudioManager.MODE_IN_COMMUNICATION
            audio.isSpeakerphoneOn = speakerOn
        }
        ownsAudio = true
        return true
    }

    /** Hands the phone's audio back exactly as it was. */
    private fun releaseAudio() {
        if (!ownsAudio) return
        ownsAudio = false
        @Suppress("DEPRECATION")
        run {
            audio.isSpeakerphoneOn = false
            audio.mode = previousMode
        }
        audio.abandonAudioFocusRequest(focusRequest)
    }

    private fun setSoundOff(off: Boolean) {
        soundOff = off
        adm.setSpeakerMute(off)
        adm.setMicrophoneMute(off)
        mic?.setEnabled(!userMuted && !off)
        main.post { if (!closed) listener.onSoundOff(off) }
    }

    /** After the other call ends: returns false if it's still going. */
    fun trySoundOn(): Boolean {
        if (closed) return false
        if (!takeAudio()) return false
        setSoundOff(false)
        return true
    }

    fun start() {
        val sound = takeAudio()
        val config = PeerConnection.RTCConfiguration(emptyList()).apply {
            sdpSemantics = PeerConnection.SdpSemantics.UNIFIED_PLAN
            continualGatheringPolicy = PeerConnection.ContinualGatheringPolicy.GATHER_ONCE
        }
        val connection = factory.createPeerConnection(config, Observer()) ?: return fail("WebRTC couldn't start on this phone.")
        pc = connection
        micSource = factory.createAudioSource(MediaConstraints())
        mic = factory.createAudioTrack("mic", micSource).also { connection.addTrack(it, listOf("phone")) }
        setSoundOff(!sound)
        // The control link for remote control: reliable and in order. It only carries input once the laptop has
        // accepted a signed "controlStart"; until then the laptop ignores anything sent on it.
        control = connection.createDataChannel("control", DataChannel.Init().apply { ordered = true })?.also { channel ->
            channel.registerObserver(object : DataChannel.Observer {
                override fun onBufferedAmountChange(previous: Long) {}
                override fun onStateChange() {}
                override fun onMessage(buffer: DataChannel.Buffer) {
                    val bytes = ByteArray(buffer.data.remaining()).also { buffer.data.get(it) }
                    val message = runCatching { JSONObject(String(bytes, Charsets.UTF_8)) }.getOrNull() ?: return
                    main.post { if (!closed) listener.onControlMessage(message) }
                }
            })
        }
        // Receive the laptop's camera; never send ours.
        connection.addTransceiver(
            MediaStreamTrack.MediaType.MEDIA_TYPE_VIDEO,
            RtpTransceiver.RtpTransceiverInit(RtpTransceiver.RtpTransceiverDirection.RECV_ONLY),
        )
        connection.createOffer(object : Sdp() {
            override fun onCreateSuccess(description: SessionDescription) {
                connection.setLocalDescription(Sdp(), description)
                // Send the offer once candidates are gathered (or after 2 s, whichever is first).
                main.postDelayed({ sendOffer() }, 2000)
            }
            override fun onCreateFailure(error: String?) = fail("Couldn't prepare the call: $error")
        }, MediaConstraints())
        main.postDelayed(::pollStats, 500)
    }

    fun onAnswer(sdp: String) {
        val connection = pc ?: return
        connection.setRemoteDescription(object : Sdp() {
            override fun onSetSuccess() {
                main.post {
                    answered = true
                    pending.forEach { connection.addIceCandidate(it) }
                    pending.clear()
                }
            }
            override fun onSetFailure(error: String?) = fail("The laptop's answer didn't work: $error")
        }, SessionDescription(SessionDescription.Type.ANSWER, sdp))
    }

    fun onLaptopCandidate(json: String) {
        val o = JSONObject(json)
        var line = o.getString("candidate")
        if (line.isBlank()) return
        if (!line.startsWith("candidate:")) line = "candidate:$line"
        val candidate = IceCandidate(o.optString("sdpMid", "0"), o.optInt("sdpMLineIndex", 0), line)
        if (answered) pc?.addIceCandidate(candidate) else pending.add(candidate)
    }

    fun setRenderer(renderer: VideoSink?) {
        sink?.let { video?.removeSink(it) }
        sink = renderer
        renderer?.let { video?.addSink(it) }
    }

    /** Sends one input message to the laptop. Dropped if the link isn't open. */
    fun sendControl(message: JSONObject) {
        val channel = control ?: return
        if (channel.state() != DataChannel.State.OPEN) return
        channel.send(DataChannel.Buffer(java.nio.ByteBuffer.wrap(message.toString().toByteArray(Charsets.UTF_8)), false))
    }

    /**
     * Detaches [renderer], but only if it's still the one attached. Switching layouts creates the new view before the
     * old one is released; clearing unconditionally then took the video away from the new view too (grey picture).
     */
    fun clearRenderer(renderer: VideoSink) {
        if (sink === renderer) setRenderer(null)
    }

    fun setMuted(muted: Boolean) {
        userMuted = muted
        mic?.setEnabled(!muted && !soundOff)
    }

    @Suppress("DEPRECATION")
    fun setSpeaker(on: Boolean) {
        speakerOn = on
        // Only while live view has the audio; never switch another call's speaker.
        if (ownsAudio) audio.isSpeakerphoneOn = on
    }

    fun close() {
        if (closed) return
        closed = true
        main.removeCallbacksAndMessages(null)
        setRenderer(null)
        control?.unregisterObserver()
        control?.dispose()
        control = null
        pc?.dispose()
        pc = null
        micSource?.dispose()
        factory.dispose()
        adm.release()
        egl.release()
        releaseAudio()
    }

    private fun sendOffer() {
        if (offerSent || closed) return
        val description = pc?.localDescription ?: return
        offerSent = true
        listener.onOffer(description.description)
    }

    private fun pollStats() {
        val connection = pc ?: return
        connection.getStats { report ->
            val level = report.statsMap.values
                .firstOrNull { it.type == "inbound-rtp" && it.members["kind"] == "audio" }
                ?.members?.get("audioLevel") as? Double
            main.post { if (!closed) listener.onLaptopLevel((level ?: 0.0).toFloat()) }
        }
        main.postDelayed(::pollStats, 250)
    }

    private fun fail(reason: String) {
        main.post { if (!closed) listener.onFailed(reason) }
    }

    private inner class Observer : PeerConnection.Observer {
        override fun onIceGatheringChange(state: PeerConnection.IceGatheringState) {
            if (state == PeerConnection.IceGatheringState.COMPLETE) main.post { sendOffer() }
        }
        override fun onIceCandidate(candidate: IceCandidate) {
            // Candidates found after the offer went out are sent on their own.
            main.post {
                if (offerSent) {
                    listener.onIceCandidate(
                        JSONObject().put("candidate", candidate.sdp).put("sdpMid", candidate.sdpMid)
                            .put("sdpMLineIndex", candidate.sdpMLineIndex).toString(),
                    )
                }
            }
        }
        override fun onConnectionChange(state: PeerConnection.PeerConnectionState) {
            main.post {
                when (state) {
                    PeerConnection.PeerConnectionState.CONNECTED -> {
                        main.removeCallbacks(dropCheck)
                        wasConnected = true
                        listener.onConnected()
                    }
                    // "Disconnected" often recovers by itself within a second or two; only treat it as a drop if it lasts.
                    PeerConnection.PeerConnectionState.DISCONNECTED -> if (wasConnected) {
                        main.removeCallbacks(dropCheck)
                        main.postDelayed(dropCheck, 3000)
                    }
                    PeerConnection.PeerConnectionState.FAILED ->
                        if (wasConnected) { if (!closed) listener.onDropped() } else fail("Couldn't connect to the laptop.")
                    else -> {}
                }
            }
        }
        override fun onAddTrack(receiver: RtpReceiver, streams: Array<out MediaStream>) {
            val track = receiver.track()
            if (track is VideoTrack) main.post {
                video = track
                sink?.let { track.addSink(it) }
            }
        }
        override fun onSignalingChange(state: PeerConnection.SignalingState) {}
        override fun onIceConnectionChange(state: PeerConnection.IceConnectionState) {}
        override fun onIceConnectionReceivingChange(receiving: Boolean) {}
        override fun onIceCandidatesRemoved(candidates: Array<out IceCandidate>) {}
        override fun onAddStream(stream: MediaStream) {}
        override fun onRemoveStream(stream: MediaStream) {}
        override fun onDataChannel(channel: DataChannel) {}
        override fun onRenegotiationNeeded() {}
    }

    private open class Sdp : SdpObserver {
        override fun onCreateSuccess(description: SessionDescription) {}
        override fun onSetSuccess() {}
        override fun onCreateFailure(error: String?) {}
        override fun onSetFailure(error: String?) {}
    }

    companion object {
        private var initialized = false

        private fun ensureInitialized(context: Context) {
            if (initialized) return
            PeerConnectionFactory.initialize(
                PeerConnectionFactory.InitializationOptions.builder(context.applicationContext).createInitializationOptions(),
            )
            initialized = true
        }
    }
}
