package edu.dku.reworld.reality

import org.json.JSONObject
import java.time.Instant
import java.time.LocalDate

enum class RealityMode { NORMAL, DEBUG }
enum class EventType { SESSION_STARTED, SESSION_PAUSED, SESSION_RESUMED, ACTIVITY_CHECKPOINT, REGION_DISCOVERED, DISCOVERY_CONFIRMED, SESSION_ENDED }
enum class Essence { FLORA, AQUA, TERRA, SKY, LIFE, CULTURE }
enum class DuplicateStatus { UNIQUE, SUSPECTED, EXACT }

class ContractException(val code: String, message: String) : IllegalArgumentException(message)

/** Parses the typed envelope before any event reaches its consumer. */
data class RealityEvent(
    val eventId: String, val sequence: Long, val eventType: EventType, val mode: RealityMode,
    val sessionId: String, val occurredAtUtc: Instant, val gameDate: LocalDate, val payload: JSONObject
) {
    companion object {
        private val uuid = Regex("""^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$""")
        private val region = Regex("""^grid-v1:-?[0-9]{1,9}:-?[0-9]{1,9}$""")
        private val photo = Regex("""^private/discoveries/[a-zA-Z0-9_-]+\.[a-zA-Z0-9]+$""")
        private val utc = Regex("""^[0-9]{4}-[0-9]{2}-[0-9]{2}T(?:[01][0-9]|2[0-3]):[0-5][0-9]:[0-5][0-9](\.[0-9]{1,9})?Z$""")
        private val date = Regex("""^[0-9]{4}-[0-9]{2}-[0-9]{2}$""")

        fun parse(json: JSONObject): RealityEvent {
            val version = integer(json, "schemaVersion")
            if (version != 1L) throw ContractException("UNSUPPORTED_VERSION", "schemaVersion: $version")
            val sequence = integer(json, "sequence").takeIf { it > 0 } ?: invalid("sequence")
            val eventId = matching(json, "eventId", uuid)
            val sessionId = matching(json, "sessionId", uuid)
            val type = enumField<EventType>(json, "eventType")
            val mode = enumField<RealityMode>(json, "mode")
            val occurredAt = matching(json, "occurredAtUtc", utc)
            val localDay = matching(json, "gameDate", date)
            if (occurredAt.startsWith("0000") || localDay.startsWith("0000")) invalid("date")
            val instant = try { Instant.parse(occurredAt) } catch (_: RuntimeException) { invalid("occurredAtUtc") }
            val gameDate = try { LocalDate.parse(localDay) } catch (_: RuntimeException) { invalid("gameDate") }
            val payload = json.optJSONObject("payload") ?: invalid("payload")
            validatePayload(type, payload)
            return RealityEvent(eventId, sequence, type, mode, sessionId, instant, gameDate, payload)
        }

        /** Activity time is cumulative for a session and local day, including on replay. */
        private fun validatePayload(type: EventType, payload: JSONObject) {
            when (type) {
                EventType.SESSION_STARTED -> {
                    if (string(payload, "verificationStatus") !in setOf("MODEL_SUPPORTED", "USER_CONFIRMED"))
                        invalid("verificationStatus")
                }
                EventType.ACTIVITY_CHECKPOINT -> {
                    if (integer(payload, "activeSeconds") !in 0..Int.MAX_VALUE.toLong()) invalid("activeSeconds")
                }
                EventType.REGION_DISCOVERED -> matching(payload, "regionId", region)
                EventType.DISCOVERY_CONFIRMED -> {
                    matching(payload, "captureId", uuid)
                    enumField<Essence>(payload, "primaryEssence")
                    enumField<DuplicateStatus>(payload, "duplicateStatus")
                    val score = (payload.opt("classificationScore") as? Number)?.toDouble()
                    if (score == null || score !in 0.0..1.0) invalid("classificationScore")
                    if (!payload.isNull("regionId")) matching(payload, "regionId", region)
                    matching(payload, "photoRef", photo)
                    val context = payload.optJSONArray("contextTags") ?: invalid("contextTags")
                    if ((0 until context.length()).any { (context.opt(it) as? String).isNullOrBlank() })
                        invalid("contextTags")
                }
                else -> Unit
            }
        }

        private fun integer(json: JSONObject, key: String): Long = when(val value = json.opt(key)) {
            is Int -> value.toLong()
            is Long -> value
            else -> invalid(key)
        }

        private fun string(json: JSONObject, key: String): String = json.opt(key) as? String ?: invalid(key)
        private fun matching(json: JSONObject, key: String, regex: Regex) =
            string(json, key).takeIf(regex::matches) ?: invalid(key)

        private inline fun <reified T : Enum<T>> enumField(json: JSONObject, key: String): T =
            enumValues<T>().firstOrNull { it.name == string(json, key) } ?: invalid(key)

        private fun invalid(key: String): Nothing = throw ContractException("INVALID_FIELD", key)
    }
}
