package com.sanezire.remotelock.protocol

import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeTrue
import org.junit.Test
import java.io.File
import java.security.KeyFactory
import java.security.KeyPairGenerator
import java.security.Signature
import java.security.spec.ECGenParameterSpec
import java.security.spec.X509EncodedKeySpec
import java.util.Base64
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.TimeUnit

class SoftwareKey : DeviceKey {
    private val pair = KeyPairGenerator.getInstance("EC").apply { initialize(ECGenParameterSpec("secp256r1")) }.generateKeyPair()
    override val publicKey: ByteArray = pair.public.encoded
    override fun sign(data: ByteArray): ByteArray =
        Signature.getInstance("SHA256withECDSA").run { initSign(pair.private); update(data); sign() }
}

private fun LinkedBlockingQueue<Event>.next(): Event = poll(15, TimeUnit.SECONDS) ?: error("timed out")

/** Skips ahead to the next event of one type; a closed or refused connection fails the test. */
private inline fun <reified T : Event> LinkedBlockingQueue<Event>.await(): T {
    while (true) {
        val event = next()
        if (event is T) return event
        if (event is Event.Closed || event is Event.Rejected) error("unexpected $event")
    }
}

class ProtocolTest {
    private val v = JSONObject(File(System.getProperty("vectors")!!).readText())
    private fun s(key: String) = v.getString(key)

    @Test fun payloadsMatchSharedVectors() {
        assertEquals(s("authPayload"), Protocol.authPayload(s("nonce"), s("fingerprint"), s("deviceId")))
        assertEquals(s("pairPayload"), Protocol.pairPayload(s("nonce"), s("fingerprint"), s("token"), s("publicKey")))
        assertEquals(s("commandPayload"), Protocol.commandPayload(s("nonce"), 7, "unlock"))
        assertEquals(s("requestPayload"), Protocol.requestPayload(s("nonce"), 8, "setSettings", s("requestBody")))
        val key = KeyFactory.getInstance("EC").generatePublic(X509EncodedKeySpec(Base64.getUrlDecoder().decode(s("publicKey"))))
        val ok = Signature.getInstance("SHA256withECDSA").run {
            initVerify(key)
            update(s("authPayload").toByteArray())
            verify(Base64.getUrlDecoder().decode(s("authSignature")))
        }
        assertTrue(ok)
    }

    @Test fun parsesThePairingCode() {
        val info = PairingInfo.parse(s("pairingUri"))!!
        assertEquals(s("laptopName"), info.laptopName)
        assertEquals(listOf("192.168.1.20", "10.0.0.5"), info.hosts)
        assertEquals(47850, info.port)
        assertEquals(s("token"), info.token)
    }

    @Test fun rejectsForeignOrPublicCodes() {
        assertNull(PairingInfo.parse("https://example.com"))
        assertNull(PairingInfo.parse("remotelock://pair?v=1"))
        assertNull(PairingInfo.parse(s("pairingUri").replace("192.168.1.20,10.0.0.5", "8.8.8.8")))
        assertNull(PairingInfo.parse(s("pairingUri").replace("192.168.1.20,10.0.0.5", "100.128.0.1")))
        assertEquals(listOf("100.101.102.103"), PairingInfo.parse(s("pairingUri").replace("192.168.1.20,10.0.0.5", "100.101.102.103"))!!.hosts)
    }

    /** Runs against a real laptop server when PAIRING_URI is set (CI does this). */
    @Test fun pairsAndControlsALiveServer() {
        val uri = System.getenv("PAIRING_URI")
        assumeTrue("PAIRING_URI not set", !uri.isNullOrBlank())
        val info = PairingInfo.parse(uri!!.trim())!!
        val host = info.hosts.first()
        val key = SoftwareKey()
        // One queue per connection, so late events from a closed one cannot leak into the next.
        fun connect(credential: Credential, fingerprint: String = info.fingerprint): Pair<LockClient, LinkedBlockingQueue<Event>> {
            val events = LinkedBlockingQueue<Event>()
            return LockClient(host, info.port, fingerprint, credential, key) { events.add(it) } to events
        }

        // A different certificate must never be accepted.
        assertTrue(connect(Credential.Paired("x"), fingerprint = "AAAA").second.next() is Event.Closed)

        val (pairing, pairingEvents) = connect(Credential.NewPairing(info.token, "JVM test"))
        val ready = pairingEvents.await<Event.Ready>()
        assertTrue(ready.status.locked)
        pairing.close()

        val (client, events) = connect(Credential.Paired(ready.deviceId))
        events.await<Event.Ready>()
        val unlock = client.send("unlock")!!
        var unlocked = false
        var accepted = false
        while (!unlocked || !accepted) when (val event = events.next()) {
            is Event.Status -> unlocked = !event.status.locked
            is Event.Result -> accepted = event.seq == unlock && event.ok
            else -> error("unexpected $event")
        }
        client.send("lock")
        assertTrue(events.await<Event.Status>().status.locked)

        // Settings round trip.
        client.send("getSettings")
        val before = events.await<Event.Settings>().settings
        assertTrue(before.phones.any { it.you && it.online })
        client.send("setSettings", JSONObject().put("ownerName", "Tester").put("sound", false).toString())
        assertTrue(events.await<Event.Result>().ok)
        val after = events.await<Event.Settings>().settings
        assertEquals("Tester", after.ownerName)
        assertEquals(false, after.sound)

        // Lock screen message (the laptop is locked) and the history.
        client.send("showMessage", "Hello from the test")
        assertTrue(events.await<Event.Result>().ok)
        assertEquals("Hello from the test", events.await<Event.Settings>().settings.phoneMessage)
        client.send("clearMessage")
        assertTrue(events.await<Event.Result>().ok)
        assertEquals(null, events.await<Event.Settings>().settings.phoneMessage)
        client.send("getActivity")
        val history = events.await<Event.Activity>().entries
        assertEquals("Locked from phone", history.first().text)
        assertTrue(history.any { it.text == "Unlocked from phone" && it.detail == "JVM test" })
        client.close()

        // The token was single use.
        val (again, againEvents) = connect(Credential.NewPairing(info.token, "second"))
        assertEquals("pairing_failed", (againEvents.next() as Event.Rejected).code)
        again.close()
    }
}
