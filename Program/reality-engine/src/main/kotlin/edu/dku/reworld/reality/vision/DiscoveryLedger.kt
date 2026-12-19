package edu.dku.reworld.reality.vision

import android.content.ContentValues
import android.database.Cursor
import android.database.sqlite.SQLiteDatabase
import edu.dku.reworld.reality.DuplicateStatus
import edu.dku.reworld.reality.Essence
import edu.dku.reworld.reality.EventDraft
import edu.dku.reworld.reality.EventType
import edu.dku.reworld.reality.RealityMode
import org.json.JSONArray
import org.json.JSONObject
import java.time.Instant
import java.time.LocalDate
import java.time.ZoneId

/** WP04 supplies a fresh in-memory snapshot. Coordinates are optional and stay private. */
data class ActiveVisionSession(
    val sessionId: String, val zone: ZoneId, val regionId: String? = null,
    val location: CaptureLocation? = null
)

interface VisionSessionAccess {
    fun mayBeginVerification(): Boolean = true
    fun activeForCapture(): ActiveVisionSession?
    fun canAssociateCapturedPhoto(sessionId: String): Boolean
}

internal data class CapturedAt(val session: ActiveVisionSession, val instant: Instant, val day: LocalDate)
internal data class DiscoveryDraft(
    val id: String, val captured: CapturedAt, val scan: ScannedImage, val chosen: Candidate,
    val candidates: List<Candidate>, val tags: List<String>
) {
    val photoRef: String get() = "private/discoveries/$id.jpg"
}

/** Journal rows and valid event rows share the same SQLite transaction. */
internal object DiscoveryLedger {
    fun create(db: SQLiteDatabase) {
        db.execSQL("""
            CREATE TABLE discoveries (
                ordinal INTEGER PRIMARY KEY AUTOINCREMENT,
                capture_id TEXT NOT NULL UNIQUE,
                sha256 TEXT NOT NULL,
                dhash INTEGER NOT NULL,
                captured_ms INTEGER NOT NULL,
                essence TEXT NOT NULL,
                latitude REAL, longitude REAL, accuracy REAL,
                wire TEXT NOT NULL,
                media_deleted INTEGER NOT NULL DEFAULT 0 CHECK(media_deleted IN (0,1))
            )
        """.trimIndent())
        db.execSQL("CREATE INDEX discovery_hash ON discoveries(sha256)")
        db.execSQL("CREATE INDEX discovery_recent ON discoveries(essence,captured_ms)")
    }

    fun commit(
        db: SQLiteDatabase, mode: RealityMode, draft: DiscoveryDraft, rules: VisionRules,
        append: (EventDraft) -> Unit
    ): JSONObject {
        db.rawQuery("SELECT wire,media_deleted FROM discoveries WHERE capture_id=?", arrayOf(draft.id)).use {
            if (it.moveToFirst()) return journalRow(it)
        }
        val capture = draft.captured
        val site = capture.session.location?.takeIf { it.usable(rules.locationLimit) }
        val current = Fingerprint(requireNotNull(draft.scan.sha), draft.scan.dHash, capture.instant.toEpochMilli(),
            draft.chosen.essence, site)
        val exact = db.rawQuery("SELECT 1 FROM discoveries WHERE sha256=? LIMIT 1", arrayOf(current.sha))
            .use(Cursor::moveToFirst)
        val duplicate = when {
            exact -> DuplicateStatus.EXACT
            site != null && nearMatch(db, current, rules) -> DuplicateStatus.SUSPECTED
            else -> DuplicateStatus.UNIQUE
        }
        val record = JSONObject().put("captureId", draft.id).put("sessionId", capture.session.sessionId)
            .put("mode", mode.name).put("gameDate", capture.day.toString())
            .put("occurredAtUtc", capture.instant.toString()).put("photoRef", draft.photoRef)
            .put("primaryEssence", draft.chosen.essence.name).put("classificationScore", draft.chosen.score)
            .put("candidates", JSONArray(draft.candidates.map(Candidate::json)))
            .put("contextTags", JSONArray(draft.tags)).put("duplicateStatus", duplicate.name)
            .put("regionId", capture.session.regionId ?: JSONObject.NULL)
            .put("accuracyMeters", site?.accuracyMeters ?: JSONObject.NULL)
            .put("fullLabels", JSONArray(draft.scan.full.map(ModelLabel::json)))
            .put("centerLabels", JSONArray(draft.scan.center.map(ModelLabel::json)))
        db.insertOrThrow("discoveries", null, ContentValues().apply {
            put("capture_id", draft.id)
            put("sha256", current.sha)
            put("dhash", current.difference)
            put("captured_ms", current.capturedMillis)
            put("essence", current.essence.name)
            put("latitude", site?.latitude)
            put("longitude", site?.longitude)
            put("accuracy", site?.accuracyMeters)
            put("wire", record.toString())
        })
        if (duplicate != DuplicateStatus.EXACT) {
            val payload = JSONObject()
            for (key in arrayOf("captureId", "primaryEssence", "classificationScore", "contextTags",
                    "duplicateStatus", "regionId", "photoRef")) payload.put(key, record.get(key))
            append(EventDraft(draft.id, EventType.DISCOVERY_CONFIRMED, capture.session.sessionId,
                capture.instant, capture.day, payload))
        }
        return record
    }

    private fun nearMatch(db: SQLiteDatabase, current: Fingerprint, rules: VisionRules): Boolean =
        db.rawQuery("""
            SELECT sha256,dhash,captured_ms,latitude,longitude,accuracy
            FROM discoveries WHERE essence=? AND captured_ms BETWEEN ? AND ? AND accuracy IS NOT NULL
        """.trimIndent(), arrayOf(current.essence.name, (current.capturedMillis - rules.nearMillis).toString(),
            (current.capturedMillis + rules.nearMillis).toString())).use { rows ->
            while (rows.moveToNext()) {
                val previous = Fingerprint(rows.getString(0), rows.getLong(1), rows.getLong(2), current.essence,
                    CaptureLocation(rows.getDouble(3), rows.getDouble(4), rows.getFloat(5)))
                if (rules.duplicate(current, previous) == DuplicateStatus.SUSPECTED) return@use true
            }
            false
        }

    fun page(db: SQLiteDatabase, limit: Int, cursor: Long?): JSONObject {
        val records = JSONArray()
        var next: Long? = null
        val filter = if (cursor == null) "" else "WHERE ordinal<?"
        val args = if (cursor == null) arrayOf((limit + 1).toString())
                   else arrayOf(cursor.toString(), (limit + 1).toString())
        db.rawQuery("SELECT ordinal,wire,media_deleted FROM discoveries $filter ORDER BY ordinal DESC LIMIT ?", args)
            .use { result ->
                while (result.moveToNext()) {
                    if (records.length() == limit)
                        return JSONObject().put("records", records).put("nextCursor", next.toString())
                    records.put(journalRow(result, 1))
                    next = result.getLong(0)
                }
            }
        return JSONObject().put("records", records).put("nextCursor", JSONObject.NULL)
    }

    fun markMediaRemoved(db: SQLiteDatabase, id: String): Boolean =
        db.update("discoveries", ContentValues().apply { put("media_deleted", 1) }, "capture_id=?", arrayOf(id)) > 0

    private fun journalRow(cursor: Cursor, offset: Int = 0): JSONObject =
        JSONObject(cursor.getString(offset)).apply { if (cursor.getInt(offset + 1) != 0) put("photoRef", JSONObject.NULL) }
}
