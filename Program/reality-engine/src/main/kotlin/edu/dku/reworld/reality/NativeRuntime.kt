package edu.dku.reworld.reality

import android.content.Context
import org.json.JSONArray
import org.json.JSONObject
import java.util.concurrent.CompletableFuture
import java.util.concurrent.CompletionException
import java.util.concurrent.CompletionStage
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicReference

data class NativeReply(val code: String, val message: String = "", val data: JSONObject? = null) {
    internal fun wire(): String = JSONObject()
        .put("code", code).put("message", message).put("data", data ?: JSONObject.NULL).toString()
}

fun interface NativeOperationHandler {
    /** Runs on the bridge caller. Use a runtime worker for long or blocking work. */
    fun request(arguments: JSONObject): NativeReply
}

/** Owns three independent workers. Only the storage worker touches the database. */
class NativeRuntime internal constructor(
    val mode: RealityMode,
    makeStore: () -> EventStore
) : AutoCloseable {
    private data class StoreSnapshot(val state: String, val page: Page? = null)
    private val snapshot = AtomicReference(StoreSnapshot("STARTING"))
    private val store = lazy(LazyThreadSafetyMode.NONE, makeStore)
    private val vision = WorkQueue("ReWorld-Vision", 2)
    private val activity = WorkQueue("ReWorld-Activity", 64)
    private val storage = WorkQueue("ReWorld-EventStorage", 128, allowActiveCancellation = false) {
        if (store.isInitialized()) store.value.close()
    }
    private val closed = AtomicBoolean()
    private val closeCompletion = CompletableFuture<Unit>()
    private val ackRequests = LinkedHashMap<List<String>, Task<Unit>>()
    private val handlers = ConcurrentHashMap<String, NativeOperationHandler>()
    private val refreshLock = Any()
    private var refresh: Task<Unit>? = null

    init {
        refreshPending()
    }

    /* The slots are intentionally fixed by the v1 contract. WP03/04 register their own handlers. */
    fun register(operation: String, handler: NativeOperationHandler) {
        require(operation in delegatedOperations) { "Operation is reserved or unknown: $operation" }
        check(handlers.putIfAbsent(operation, handler) == null) { "Handler already registered: $operation" }
    }

    internal fun delegate(operation: String, args: JSONObject): NativeReply =
        handlers[operation]?.request(args) ?: NativeReply("NOT_IMPLEMENTED", operation)

    fun <T> submitVision(action: () -> T): Submission<T> = vision.submit(action)
    fun <T> submitActivity(action: () -> T): Submission<T> = activity.submit(action)

    /** Busy means the caller still owns the event and must retry with the same event ID. */
    fun publish(draft: EventDraft): Submission<PublishReceipt> {
        val detached = draft.copy(payload = JSONObject(draft.payload.toString()))
        return storage.submit {
            whileStoring {
                val saved = store.value.publish(detached)
                snapshot.set(StoreSnapshot("READY", saved.page))
                saved.receipt
            }
        }
    }

    internal fun hasHandler(operation: String): Boolean = handlers.containsKey(operation)

    internal fun <T> discoveryStore(action: (SqliteEventStore) -> T): Submission<T> =
        storage.submit { action(store.value as SqliteEventStore) }

    internal fun commitDiscovery(
        draft: edu.dku.reworld.reality.vision.DiscoveryDraft,
        rules: edu.dku.reworld.reality.vision.VisionRules,
        prepareMedia: () -> Unit
    ): Submission<JSONObject> = storage.submit {
        whileStoring {
            prepareMedia()
            val (record, page) = (store.value as SqliteEventStore).commitDiscovery(draft, rules)
            snapshot.set(StoreSnapshot("READY", page))
            record
        }
    }
    internal fun <T> sessionRead(action: (SqliteEventStore) -> T): Submission<T> =
        storage.submit { action(store.value as SqliteEventStore) }

    internal fun commitSession(change: edu.dku.reworld.reality.exploration.SessionChange):
            Submission<edu.dku.reworld.reality.exploration.SessionRecord> = storage.submit {
        whileStoring {
            val (record, page) = (store.value as SqliteEventStore).commitSession(change)
            snapshot.set(StoreSnapshot("READY", page))
            record
        }
    }

    internal fun eventStoreAvailable(): Boolean = !closed.get() && snapshot.get().state == "READY"

    /** A bounded immutable prefix is published only after a storage transaction commits. */
    fun readPendingEvents(limit: Int): NativeReply {
        if (limit !in 1..128) return NativeReply("INVALID_FIELD", "limit")
        if (closed.get()) return NativeReply("INVALID_STATE", "runtime is closing")
        val view = snapshot.get()
        val page = view.page
        if (page == null) {
            refreshPending()
            return if (view.state == "FAILED") NativeReply("STORAGE_ERROR", "retry required")
                else NativeReply("BUSY", "opening event store")
        }
        val events = JSONArray()
        for (wire in page.wireRecords.take(limit)) events.put(JSONObject(wire))
        return NativeReply("OK", data = JSONObject().put("events", events))
    }

    /**
     * A bounded command ledger lets synchronous JNI poll an async acknowledgement.
     * The same ID set is coalesced while in flight. OK follows commit.
     */
    @Synchronized
    fun acknowledgeEvents(ids: List<String>): NativeReply {
        if (ids.size > 128 || ids.any { !eventId.matches(it) })
            return NativeReply("INVALID_FIELD", "ids")
        if (closed.get()) return NativeReply("INVALID_STATE", "runtime is closing")
        if (ids.isEmpty()) return NativeReply("OK")
        val key = ids.distinct().sorted()
        val previous = ackRequests[key]
        if (previous != null) {
            val result = previous.completedResult()
            if (!result.isDone) return NativeReply("BUSY", "acknowledgement pending")
            ackRequests.remove(key)
            return try {
                result.join()
                NativeReply("OK")
            } catch (_: CompletionException) {
                NativeReply("STORAGE_ERROR", "retry acknowledgement")
            }
        }
        if (ackRequests.size >= 128) {
            val oldestResult = ackRequests.entries.firstOrNull { it.value.completedResult().isDone }
                ?: return NativeReply("BUSY", "acknowledgement queue full")
            ackRequests.remove(oldestResult.key)
        }
        return when (val offered = storage.submit {
            whileStoring {
                snapshot.set(StoreSnapshot("READY", store.value.ack(key)))
            }
        }) {
            is Submission.Accepted -> {
                ackRequests[key] = offered.task
                NativeReply("BUSY", "acknowledgement pending")
            }
            Submission.Busy -> NativeReply("BUSY", "event storage queue full")
            Submission.Closed -> NativeReply("INVALID_STATE", "runtime is closing")
        }
    }

    fun diagnostics(): JSONObject {
        val view = snapshot.get()
        return JSONObject()
            .put("workers", JSONArray().put(vision.diagnostics()).put(activity.diagnostics()).put(storage.diagnostics()))
            .put("eventStore", JSONObject()
                .put("state", if (closed.get()) "CLOSING" else view.state)
                .put("pendingCount", view.page?.pendingCount ?: JSONObject.NULL)
                .put("mode", mode.name))
            .put("saveRevision", JSONObject.NULL)
    }

    private fun refreshPending() = synchronized(refreshLock) {
        if (closed.get() || snapshot.get().page != null || refresh?.completedResult()?.isDone == false)
            return@synchronized
        when (val offered = storage.submit {
            whileStoring {
                snapshot.set(StoreSnapshot("READY", store.value.pending()))
            }
        }) {
            is Submission.Accepted -> refresh = offered.task
            else -> Unit
        }
    }

    private fun <T> whileStoring(action: () -> T): T {
        try {
            return action()
        } catch (error: ContractException) {
            throw error
        } catch (error: Exception) {
            // An uncertain commit makes the cached prefix unsafe until SQLite is read again.
            snapshot.set(StoreSnapshot("FAILED"))
            throw error
        }
    }

    override fun close() {
        if (!closed.compareAndSet(false, true)) return
        // Producers may still deliver results while they drain. Close SQLite after them.
        CompletableFuture.allOf(vision.close(), activity.close()).whenComplete { _, producerError ->
            storage.close().whenComplete { _, storageError ->
                val error = producerError ?: storageError
                if (error == null) closeCompletion.complete(Unit) else closeCompletion.completeExceptionally(error)
            }
        }
    }

    fun whenClosed(): CompletionStage<Unit> = closeCompletion.thenApply { it }

    companion object {
        internal val delegatedOperations = setOf(
            "requestPermissions", "beginVerificationCapture", "startSession", "pauseSession", "resumeSession",
            "endSession", "captureDiscovery", "confirmCandidate", "cancelCapture", "getSessionSnapshot",
            "getVisitedRegions", "getDiscoveryRecords", "getCaptureStatus", "confirmOutdoor", "deleteDiscoveryMedia"
        )
        private val eventId = Regex("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$")

        /** Standalone diagnostics use separate DEBUG databases and never attach to the normal bridge. */
        fun openDiagnosticRuntime(context: Context, runId: String): NativeRuntime {
            require(runId.matches(Regex("[a-z0-9_-]{1,50}")))
            val app = context.applicationContext
            return NativeRuntime(RealityMode.DEBUG) { SqliteEventStore(app, "reworld_check_${runId}_debug.db", RealityMode.DEBUG) }
        }

        internal fun openNormal(context: Context): NativeRuntime =
            NativeRuntime(RealityMode.NORMAL) { SqliteEventStore(context, "reworld_reality_normal.db", RealityMode.NORMAL) }
    }
}
