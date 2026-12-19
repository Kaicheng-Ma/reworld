package edu.dku.reworld.reality

import android.content.ContentValues
import android.content.Context
import android.database.sqlite.SQLiteDatabase
import android.database.sqlite.SQLiteOpenHelper
import edu.dku.reworld.reality.vision.DiscoveryDraft
import edu.dku.reworld.reality.vision.DiscoveryLedger
import edu.dku.reworld.reality.vision.VisionRules
import edu.dku.reworld.reality.exploration.RegionBounds
import edu.dku.reworld.reality.exploration.SessionChange
import edu.dku.reworld.reality.exploration.SessionLedger
import edu.dku.reworld.reality.exploration.SessionRecord
import org.json.JSONObject
import java.time.Instant
import java.time.LocalDate

/** Producers supply stable IDs; the storage thread alone assigns the next sequence. */
data class EventDraft(
    val eventId: String,
    val eventType: EventType,
    val sessionId: String,
    val occurredAtUtc: Instant,
    val gameDate: LocalDate,
    val payload: JSONObject
) {
    internal fun wire(mode: RealityMode, sequence: Long): JSONObject = JSONObject()
        .put("schemaVersion", 1)
        .put("eventId", eventId)
        .put("sequence", sequence)
        .put("eventType", eventType.name)
        .put("mode", mode.name)
        .put("sessionId", sessionId)
        .put("occurredAtUtc", occurredAtUtc.toString())
        .put("gameDate", gameDate.toString())
        .put("payload", payload)
}

data class PublishReceipt(val eventId: String, val sequence: Long, val duplicate: Boolean)

internal data class Page(val wireRecords: List<String>, val pendingCount: Long)
internal data class CommittedEvent(val receipt: PublishReceipt, val page: Page)

internal interface EventStore : AutoCloseable {
    fun pending(): Page
    fun publish(draft: EventDraft): CommittedEvent
    fun ack(ids: List<String>): Page
}

/** An app-private database per mode, opened and used only by the Event Storage Worker. */
internal class SqliteEventStore(context: Context, databaseName: String, private val mode: RealityMode) :
    SQLiteOpenHelper(context, databaseName, null, 3), EventStore {

    override fun onConfigure(db: SQLiteDatabase) {
        db.execSQL("PRAGMA synchronous=FULL")
    }

    override fun onCreate(db: SQLiteDatabase) {
        db.execSQL("""
            CREATE TABLE reality_events (
                mode TEXT NOT NULL CHECK(mode IN ('NORMAL','DEBUG')),
                event_id TEXT NOT NULL,
                sequence INTEGER NOT NULL CHECK(sequence > 0),
                wire TEXT NOT NULL,
                acked INTEGER NOT NULL DEFAULT 0 CHECK(acked IN (0,1)),
                PRIMARY KEY(mode, event_id),
                UNIQUE(mode, sequence)
            )
        """.trimIndent())
        db.execSQL("CREATE INDEX pending_order ON reality_events(mode, acked, sequence)")
        DiscoveryLedger.create(db)
        SessionLedger.create(db)
    }

    override fun onUpgrade(db: SQLiteDatabase, oldVersion: Int, newVersion: Int) {
        check(oldVersion in 1..2 && newVersion == 3) { "Missing database migration: $oldVersion -> $newVersion" }
        if (oldVersion < 2) DiscoveryLedger.create(db)
        SessionLedger.create(db)
    }

    override fun pending(): Page = readPage(writableDatabase)

    override fun publish(draft: EventDraft): CommittedEvent = transact { db -> append(db, draft) }

    private fun append(db: SQLiteDatabase, draft: EventDraft): CommittedEvent {
        // Preserve acknowledged IDs so retries after restarts cannot create a second reward.
        val existing = db.rawQuery(
            "SELECT sequence FROM reality_events WHERE mode=? AND event_id=?",
            arrayOf(mode.name, draft.eventId)
        ).use { if (it.moveToFirst()) it.getLong(0) else null }
        return if (existing != null) {
            CommittedEvent(PublishReceipt(draft.eventId, existing, true), readPage(db))
        } else {
            val last = db.rawQuery(
                "SELECT COALESCE(MAX(sequence),0) FROM reality_events WHERE mode=?",
                arrayOf(mode.name)
            ).use { it.moveToFirst(); it.getLong(0) }
            check(last < Long.MAX_VALUE) { "Sequence exhausted" }
            val sequence = last + 1
            val wire = draft.wire(mode, sequence)
            RealityEvent.parse(wire)
            db.insertOrThrow("reality_events", null, ContentValues().apply {
                put("mode", mode.name)
                put("event_id", draft.eventId)
                put("sequence", sequence)
                put("wire", wire.toString())
            })
            CommittedEvent(PublishReceipt(draft.eventId, sequence, false), readPage(db))
        }
    }

    internal fun readSession(): SessionRecord? = SessionLedger.load(writableDatabase)

    internal fun readRegions(bounds: RegionBounds?): JSONObject = SessionLedger.snapshot(writableDatabase, bounds)

    internal fun commitSession(change: SessionChange): Pair<SessionRecord, Page> = transact { db ->
        val record = SessionLedger.commit(db, change) { append(db, it) }
        record to readPage(db)
    }

    internal fun commitDiscovery(draft: DiscoveryDraft, rules: VisionRules): Pair<JSONObject, Page> = transact { db ->
        val record = DiscoveryLedger.commit(db, mode, draft, rules) { append(db, it) }
        record to readPage(db)
    }

    internal fun discoveryPage(limit: Int, cursor: Long?): JSONObject =
        DiscoveryLedger.page(writableDatabase, limit, cursor)

    internal fun markDiscoveryMediaRemoved(id: String): Boolean =
        transact { db -> DiscoveryLedger.markMediaRemoved(db, id) }
    override fun ack(ids: List<String>): Page = transact { db ->
        val values = ContentValues().apply { put("acked", 1) }
        for (id in ids) {
            db.update("reality_events", values, "mode=? AND event_id=? AND acked=0",
                arrayOf(mode.name, id))
        }
        readPage(db)
    }

    private fun readPage(db: SQLiteDatabase): Page {
        val first = db.rawQuery(
            "SELECT wire FROM reality_events WHERE mode=? AND acked=0 ORDER BY sequence LIMIT 128",
            arrayOf(mode.name)
        ).use { result ->
            buildList { while (result.moveToNext()) add(result.getString(0)) }
        }
        val count = db.rawQuery(
            "SELECT COUNT(*) FROM reality_events WHERE mode=? AND acked=0", arrayOf(mode.name)
        ).use { it.moveToFirst(); it.getLong(0) }
        return Page(first, count)
    }

    private fun <T> transact(action: (SQLiteDatabase) -> T): T {
        val db = writableDatabase
        db.beginTransaction()
        try {
            val value = action(db)
            db.setTransactionSuccessful()
            return value
        } finally {
            // Returning to the caller happens only once the transaction has committed.
            db.endTransaction()
        }
    }
}
