package edu.dku.reworld.reality.exploration

import android.content.ContentValues
import android.database.sqlite.SQLiteDatabase
import edu.dku.reworld.reality.EventDraft
import edu.dku.reworld.reality.EventType
import org.json.JSONArray
import org.json.JSONObject
import java.time.Instant

internal data class RegionBounds(val minX: Int, val minY: Int, val maxX: Int, val maxY: Int)

internal data class SessionChange(
    val expectedRevision: Long, val record: SessionRecord, val events: List<EventDraft>,
    val visit: RegionVisit? = null
)

/** Persistent state, region visits, and their public events commit in the same transaction. */
internal object SessionLedger {
    fun create(db: SQLiteDatabase) {
        db.execSQL("CREATE TABLE exploration_head (id INTEGER PRIMARY KEY CHECK(id=1), wire TEXT NOT NULL)")
        db.execSQL("CREATE TABLE exploration_sessions (session_id TEXT PRIMARY KEY, wire TEXT NOT NULL)")
        db.execSQL("""
            CREATE TABLE explored_regions (
                region_id TEXT PRIMARY KEY,
                grid_version INTEGER NOT NULL, x INTEGER NOT NULL, y INTEGER NOT NULL,
                first_at TEXT NOT NULL, last_at TEXT NOT NULL,
                visits INTEGER NOT NULL CHECK(visits > 0), session_id TEXT NOT NULL
            )
        """.trimIndent())
        db.execSQL("CREATE INDEX explored_region_bounds ON explored_regions(x,y)")
    }

    fun load(db: SQLiteDatabase): SessionRecord? =
        db.rawQuery("SELECT wire FROM exploration_head WHERE id=1", null).use {
            if (it.moveToFirst()) SessionRecord.parse(it.getString(0)) else null
        }

    fun commit(db: SQLiteDatabase, change: SessionChange, append: (EventDraft) -> Unit): SessionRecord {
        val persisted = load(db)
        if (persisted == change.record || (change.visit != null && persisted == change.record.copy(newRegions = change.record.newRegions + 1)))
            return requireNotNull(persisted)  // A retry after a committed write must not count the visit twice.

        check((persisted?.revision ?: 0) == change.expectedRevision) { "Unexpected exploration revision" }
        var record = change.record
        change.events.forEach(append)
        change.visit?.let { visit ->
            val first = visit(db, record.id, visit)
            if (first) {
                record = record.copy(newRegions = record.newRegions + 1)
                append(record.event(EventType.REGION_DISCOVERED, visit.utc, JSONObject()
                    .put("regionId", visit.cell.id).put("gridVersion", visit.cell.version)
                    .put("x", visit.cell.x).put("y", visit.cell.y)))
            }
        }
        val wire = record.json().toString()
        db.insertWithOnConflict("exploration_head", null, ContentValues().apply {
            put("id", 1); put("wire", wire)
        }, SQLiteDatabase.CONFLICT_REPLACE).also { check(it >= 0) }
        db.insertWithOnConflict("exploration_sessions", null, ContentValues().apply {
            put("session_id", record.id); put("wire", wire)
        }, SQLiteDatabase.CONFLICT_REPLACE).also { check(it >= 0) }
        return record
    }

    private fun visit(db: SQLiteDatabase, sessionId: String, visit: RegionVisit): Boolean {
        val key = visit.cell.id
        val previous = db.rawQuery("SELECT visits,last_at FROM explored_regions WHERE region_id=?", arrayOf(key))
            .use { rows -> if (rows.moveToFirst()) rows.getLong(0) to Instant.parse(rows.getString(1)) else null }
        val last = if (previous != null && previous.second > visit.utc) previous.second else visit.utc
        val changes = ContentValues().apply {
            put("last_at", last.toString()); put("session_id", sessionId)
            put("visits", (previous?.first ?: 0) + 1)
        }
        if (previous != null) {
            check(db.update("explored_regions", changes, "region_id=?", arrayOf(key)) == 1)
            return false
        }
        changes.put("region_id", key); changes.put("grid_version", visit.cell.version)
        changes.put("x", visit.cell.x); changes.put("y", visit.cell.y)
        changes.put("first_at", visit.utc.toString())
        db.insertOrThrow("explored_regions", null, changes)
        return true
    }

    /** Limit large viewports while retaining the global count and current position. */
    fun snapshot(db: SQLiteDatabase, bounds: RegionBounds?): JSONObject {
        val record = load(db)
        val total = db.rawQuery("SELECT COUNT(*) FROM explored_regions", null)
            .use { it.moveToFirst(); it.getLong(0) }
        val rows = JSONArray()
        var more = false
        val where = if (bounds == null) "" else "WHERE x BETWEEN ? AND ? AND y BETWEEN ? AND ?"
        val args = bounds?.let { arrayOf(it.minX.toString(), it.maxX.toString(), it.minY.toString(), it.maxY.toString()) }
        db.rawQuery("""
            SELECT region_id,grid_version,x,y,first_at,last_at,visits,session_id
            FROM explored_regions $where ORDER BY x,y LIMIT 513
        """.trimIndent(), args).use {
            while (it.moveToNext()) {
                if (rows.length() == 512) { more = true; break }
                rows.put(JSONObject().put("regionId", it.getString(0)).put("gridVersion", it.getInt(1))
                    .put("x", it.getInt(2)).put("y", it.getInt(3)).put("firstVisitedAtUtc", it.getString(4))
                    .put("lastVisitedAtUtc", it.getString(5)).put("visitCount", it.getLong(6))
                    .put("sessionId", it.getString(7)))
            }
        }
        return JSONObject().put("gridVersion", 1).put("currentRegionId", record?.currentRegionId ?: JSONObject.NULL)
            .put("records", rows).put("totalVisited", total).put("newRegionsThisSession", record?.newRegions ?: 0)
            .put("hasMoreWithinBounds", more)
    }
}
