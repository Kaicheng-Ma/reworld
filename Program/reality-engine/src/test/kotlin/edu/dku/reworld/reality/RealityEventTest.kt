package edu.dku.reworld.reality

import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test

class RealityEventTest {
    @Test fun sharedVectors() {
        val fixture = javaClass.getResourceAsStream("/reality-events.v1.json")!!
            .bufferedReader(Charsets.UTF_8).use { it.readText() }
        val vectors = JSONArray(fixture)
        for (i in 0 until vectors.length()) {
            val vector = vectors.getJSONObject(i)
            val name = vector.getString("name")
            val input = vector.getJSONObject("input")
            val expectedError = vector.optString("error")
            if (expectedError.isNotEmpty()) {
                val error = assertThrows(name, ContractException::class.java) { RealityEvent.parse(input) }
                assertEquals(name, expectedError, error.code)
            } else {
                val result = RealityEvent.parse(input)
                val signature = listOf(result.eventId, result.mode, result.eventType, result.sessionId,
                    result.occurredAtUtc, result.gameDate, result.sequence).joinToString("|")
                assertEquals(name, vector.getString("want"), signature)
            }
        }
        println("Re:World Kotlin shared vectors: ${vectors.length()} passed")
    }

    @Test fun nativeFacadeDoesNotFabricateEvents() {
        assertEquals("INVALID_STATE", JSONObject(NativeBridge.request("readPendingEvents", """{"limit":10}""")).getString("code"))
        assertEquals("INVALID_FIELD", JSONObject(NativeBridge.request("initialize", """{"schemaVersion":1,"mode":"DEBUG"}""")).getString("code"))
        assertEquals("NATIVE_UNAVAILABLE", JSONObject(NativeBridge.request("initialize", """{"schemaVersion":1,"mode":"NORMAL"}""")).getString("code"))
    }
}
