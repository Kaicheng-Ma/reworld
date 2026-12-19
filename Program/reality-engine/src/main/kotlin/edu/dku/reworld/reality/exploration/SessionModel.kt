package edu.dku.reworld.reality.exploration

import edu.dku.reworld.reality.EventDraft
import edu.dku.reworld.reality.EventType
import org.json.JSONObject
import java.time.Instant
import java.time.LocalDate
import java.time.ZoneId
import java.util.UUID
import kotlin.math.min

internal enum class SessionState { IDLE, VERIFYING, ACTIVE, PAUSED, ENDING, ENDED, FAILED }

internal data class SessionRecord(
    val id: String, val verificationId: String, val verificationStatus: String,
    val started: Instant, val zone: ZoneId, val state: SessionState,
    val revision: Long, val millisByDay: Map<LocalDate, Long> = emptyMap(),
    val currentRegionId: String? = null, val newRegions: Int = 0,
    val reason: String? = null, val ended: Instant? = null
) {
    fun json(): JSONObject = JSONObject()
        .put("sessionId", id).put("verificationId", verificationId).put("verificationStatus", verificationStatus)
        .put("startedAtUtc", started.toString()).put("zoneId", zone.id).put("state", state.name)
        .put("revision", revision).put("millisByDay", JSONObject(millisByDay.mapKeys { it.key.toString() }))
        .put("currentRegionId", currentRegionId ?: JSONObject.NULL).put("newRegionsThisSession", newRegions)
        .put("reason", reason ?: JSONObject.NULL).put("endedAtUtc", ended?.toString() ?: JSONObject.NULL)

    fun event(type: EventType, at: Instant, payload: JSONObject, day: LocalDate = at.atZone(zone).toLocalDate()): EventDraft {
        val idempotencyKey = "reworld-session:$id:$revision:${type.name}:$day"
        return EventDraft(UUID.nameUUIDFromBytes(idempotencyKey.toByteArray(Charsets.UTF_8)).toString(),
            type, id, at, day, payload)
    }

    fun seconds() = millisByDay.values.sum() / 1000

    companion object {
        fun parse(wire: String): SessionRecord {
            val data = JSONObject(wire)
            val totals = data.getJSONObject("millisByDay")
            return SessionRecord(
                data.getString("sessionId"), data.getString("verificationId"), data.getString("verificationStatus"),
                Instant.parse(data.getString("startedAtUtc")), ZoneId.of(data.getString("zoneId")),
                SessionState.valueOf(data.getString("state")), data.getLong("revision"),
                totals.keys().asSequence().associate { LocalDate.parse(it) to totals.getLong(it) },
                optional(data, "currentRegionId"), data.getInt("newRegionsThisSession"),
                optional(data, "reason"), optional(data, "endedAtUtc")?.let(Instant::parse)
            )
        }

        private fun optional(json: JSONObject, key: String) = if (json.isNull(key)) null else json.getString(key)
    }
}

internal data class ClockPoint(val millis: Long, val utc: Instant)
internal data class ClockAdvance(
    val totals: Map<LocalDate, Long>, val completedDays: Map<LocalDate, Instant>, val end: ClockPoint?
)

/** Count from the monotonic anchor and split at civil midnight in the saved time zone. */
internal object ActiveClock {
    fun advance(record: SessionRecord, previous: ClockPoint?, current: Long, maxGap: Long): ClockAdvance {
        if (previous == null) return ClockAdvance(record.millisByDay, emptyMap(), null)
        val elapsed = current - previous.millis
        if (elapsed < 0 || elapsed > maxGap) return ClockAdvance(record.millisByDay, emptyMap(), null)
        val until = Instant.ofEpochMilli(previous.utc.toEpochMilli() + elapsed)
        val totals = record.millisByDay.toMutableMap()
        val touched = linkedMapOf<LocalDate, Instant>()
        var cursor = Instant.ofEpochMilli(previous.utc.toEpochMilli())
        while (cursor < until) {
            val day = cursor.atZone(record.zone).toLocalDate()
            val nextDay = day.plusDays(1).atStartOfDay(record.zone).toInstant()
            val stop = min(until.toEpochMilli(), nextDay.toEpochMilli())
            val end = Instant.ofEpochMilli(stop)
            val slice = stop - cursor.toEpochMilli()
            totals[day] = (totals[day] ?: 0L) + slice
            touched[day] = end
            cursor = end
        }
        return ClockAdvance(totals, touched, ClockPoint(current, until))
    }

    fun checkpoints(old: SessionRecord, after: SessionRecord, touched: Map<LocalDate, Instant>): List<EventDraft> =
        touched.mapNotNull { (date, end) ->
            val newSeconds = (after.millisByDay[date] ?: 0) / 1000
            val oldSeconds = (old.millisByDay[date] ?: 0) / 1000
            if (newSeconds == oldSeconds) null else after.event(EventType.ACTIVITY_CHECKPOINT, end,
                JSONObject().put("activeSeconds", newSeconds), date)
        }

    /** A persisted ACTIVE state cannot safely credit unseen time after process death. */
    fun recover(record: SessionRecord): SessionRecord =
        if (record.state == SessionState.ACTIVE) record.copy(state = SessionState.PAUSED,
            revision = record.revision + 1, reason = "PROCESS_INTERRUPTED") else record
}

internal data class ExplorationRules(
    val gridVersion: Int, val size: Double, val sampleMillis: Long, val accuracy: Float,
    val consecutive: Int, val dwellMillis: Long, val maxAgeMillis: Long,
    val checkpointMillis: Long, val trustedGapMillis: Long, val boundary: Double
) {
    companion object {
        fun from(data: JSONObject): ExplorationRules {
            require(data.getInt("schemaVersion") == 1 && data.getInt("gridVersion") == 1)
            return ExplorationRules(1, data.getDouble("targetMeters"),
                data.getLong("sampleSeconds") * 1000, data.getDouble("maxAccuracyMeters").toFloat(),
                data.getInt("newRegionConsecutiveFixes"), data.getLong("minRegionDwellSeconds") * 1000,
                data.getLong("maxFixAgeSeconds") * 1000, data.getLong("checkpointSeconds") * 1000,
                data.getLong("maxTrustedGapSeconds") * 1000, data.getDouble("boundaryMeters")).also {
                require(it.size > 2 * it.boundary && it.boundary >= 0 && it.accuracy > 0 && it.sampleMillis > 0)
                require(it.consecutive >= 2 && it.dwellMillis > 0 && it.maxAgeMillis >= it.sampleMillis)
                require(it.checkpointMillis > 0 && it.trustedGapMillis >= it.checkpointMillis)
            }
        }
    }
}
