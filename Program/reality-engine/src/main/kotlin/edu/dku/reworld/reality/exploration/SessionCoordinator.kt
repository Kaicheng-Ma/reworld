package edu.dku.reworld.reality.exploration

import android.Manifest
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.location.LocationManager
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.util.Log
import edu.dku.reworld.reality.EventType
import edu.dku.reworld.reality.NativeReply
import edu.dku.reworld.reality.NativeRuntime
import edu.dku.reworld.reality.Submission
import edu.dku.reworld.reality.Task
import edu.dku.reworld.reality.vision.ActiveVisionSession
import edu.dku.reworld.reality.vision.CaptureLocation
import edu.dku.reworld.reality.vision.VisionCoordinator
import edu.dku.reworld.reality.vision.VisionSessionAccess
import org.json.JSONObject
import java.time.Instant
import java.time.ZoneId
import java.util.UUID
import java.util.concurrent.ExecutionException
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicReference

/** Activity Worker is the sole owner of session controls, fixes, and clock anchors. */
class SessionCoordinator internal constructor(
    private val app: Context, private val runtime: NativeRuntime, private val vision: VisionCoordinator
) : VisionSessionAccess {
    private data class View(
        val record: SessionRecord? = null, val anchor: ClockPoint? = null, val fix: GridFix? = null,
        val quality: String = "UNAVAILABLE", val loaded: Boolean = false, val ending: Boolean = false
    )

    @Volatile private var view = View()
    @Volatile private var config: ExplorationRules? = null
    private lateinit var gate: GridGate
    private var reservedGrant: VisionCoordinator.VerificationGrant? = null
    private var nextStartedAt: ClockPoint? = null
    private val serviceRetry = Handler(Looper.getMainLooper())
    private var lastServiceSignal = 0L
    private val latestFix = AtomicReference<Pair<String, GridFix>?>()
    private val fixPosted = AtomicBoolean()
    private val tickPosted = AtomicBoolean()
    private val loadPosted = AtomicBoolean()
    private val commands = LinkedHashMap<String, Task<NativeReply>>()

    internal fun register() {
        vision.useSessionAccess(this)
        runtime.register("startSession") { args ->
            val id = args.opt("verificationId") as? String
            if (id.isNullOrBlank()) NativeReply("INVALID_FIELD", "verificationId")
            else activityCommand("start:$id") { start(id) }
        }
        for ((operation, command) in mapOf("pauseSession" to "PAUSE", "resumeSession" to "RESUME", "endSession" to "STOP")) {
            runtime.register(operation) { args ->
                val id = args.opt("sessionId") as? String
                if (id.isNullOrBlank()) NativeReply("INVALID_FIELD", "sessionId")
                else activityCommand("$command:$id") { control(id, command) }
            }
        }
        runtime.register("getSessionSnapshot") {
            if (!view.loaded) {
                offerLoad()
                NativeReply("BUSY", "Loading session state")
            } else NativeReply("OK", data = JSONObject().put("snapshot", snapshot()))
        }
        runtime.register("getVisitedRegions", ::queryRegions)
        offerLoad()
    }

    /** Route the shared permission operation through one handler so WP03 and WP04 coexist. */
    internal fun permissions(args: JSONObject): NativeReply {
        val data = args.optJSONArray("permissions") ?: return NativeReply("INVALID_FIELD", "permissions")
        if (data.length() !in 1..4) return NativeReply("INVALID_FIELD", "permissions")
        val names = (0 until data.length()).map {
            data.opt(it) as? String ?: return NativeReply("INVALID_FIELD", "permissions")
        }.toSet()
        val supported = setOf("CAMERA", Manifest.permission.CAMERA, "LOCATION", "FINE_LOCATION",
            Manifest.permission.ACCESS_FINE_LOCATION, Manifest.permission.ACCESS_COARSE_LOCATION)
        if (names.any { it !in supported }) return NativeReply("INVALID_FIELD", "Unsupported permission")
        val result = JSONObject()
            .put("cameraGranted", app.checkSelfPermission(Manifest.permission.CAMERA) == PackageManager.PERMISSION_GRANTED)
            .put("preciseLocationGranted", hasFine())
        if (names.any { it !in setOf("CAMERA", Manifest.permission.CAMERA) } && !hasFine()) {
            return try {
                app.startActivity(Intent(app, LocationPermissionActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
                NativeReply("BUSY", "Location permission prompt opened", result)
            } catch (_: RuntimeException) {
                NativeReply("PERMISSION_DENIED", "Open Re:World in the foreground to grant location", result)
            }
        }
        return NativeReply("OK", data = result)
    }

    override fun mayBeginVerification(): Boolean = !view.ending &&
        view.record?.state !in setOf(SessionState.ACTIVE, SessionState.PAUSED)
    internal fun sampleMillis() = config?.sampleMillis ?: 5_000L

    fun snapshot(): JSONObject {
        val copy = view
        val record = copy.record
        val now = SystemClock.elapsedRealtime()
        val anchor = copy.anchor
        val live = if (anchor != null && record?.state == SessionState.ACTIVE && !copy.ending)
            (now - anchor.millis).takeIf { it in 0..requireNotNull(config).trustedGapMillis } ?: 0L else 0L
        val state = when {
            copy.ending -> SessionState.ENDING
            mayBeginVerification() && vision.verificationInProgress() -> SessionState.VERIFYING
            else -> record?.state ?: SessionState.IDLE
        }
        val stale = copy.fix != null && !fresh(copy.fix, now)
        return JSONObject().put("state", state.name).put("mode", runtime.mode.name)
            .put("sessionId", record?.id ?: JSONObject.NULL)
            .put("activeSeconds", ((record?.millisByDay?.values?.sum() ?: 0L) + live) / 1000)
            .put("verificationStatus", record?.verificationStatus ?: "NONE")
            .put("reason", record?.reason ?: JSONObject.NULL)
            .put("locationQuality", if (stale) "WEAK" else copy.quality)
            .put("currentRegionId", record?.currentRegionId ?: JSONObject.NULL)
            .put("newRegionsThisSession", record?.newRegions ?: 0)
            .put("serviceReady", anchor != null)
            .put("summary", if (record?.state == SessionState.ENDED) JSONObject()
                .put("activeSeconds", record.seconds()).put("newRegions", record.newRegions)
                .put("endedAtUtc", record.ended?.toString() ?: JSONObject.NULL) else JSONObject.NULL)
    }

    override fun activeForCapture(): ActiveVisionSession? {
        val copy = view
        val record = copy.record ?: return null
        if (record.state != SessionState.ACTIVE || copy.anchor == null || copy.ending) return null
        val fix = copy.fix?.takeIf { copy.quality == "GOOD" && fresh(it, SystemClock.elapsedRealtime()) }
        val cell = fix?.let { config?.let { rules -> ExplorationGrid(rules).point(fix.latitude, fix.longitude)?.cell?.id } }
        return ActiveVisionSession(record.id, record.zone, record.currentRegionId?.takeIf { it == cell },
            fix?.let { CaptureLocation(it.latitude, it.longitude, it.accuracy) })
    }

    override fun canAssociateCapturedPhoto(sessionId: String): Boolean = view.record?.id == sessionId

    internal fun serviceReady(sessionId: String): Boolean = serviceCommand {
        val record = view.record
        if (record?.id != sessionId || record.state != SessionState.ACTIVE) return@serviceCommand
        if (view.anchor == null) {
            val anchor = clockPoint()
            view = view.copy(anchor = anchor)
            lastServiceSignal = anchor.millis
        }
        Log.i(TAG, "location service ready")
    }

    internal fun serviceInterrupted(sessionId: String, reason: String): Boolean = serviceCommand {
        val record = view.record
        if (record?.id == sessionId && record.state == SessionState.ACTIVE) {
            val cut = lastServiceSignal
            finishActive(record, SessionState.PAUSED, EventType.SESSION_PAUSED, reason, cut)
            Log.i(TAG, "session paused reason=$reason")
        }
    }

    internal fun notificationCommand(sessionId: String, action: String): Boolean = serviceCommand {
        control(sessionId, action)
    }

    internal fun tick(sessionId: String, powerOn: Boolean) {
        if (!tickPosted.compareAndSet(false, true)) return
        val submission = runtime.submitActivity {
            try {
                val record = view.record ?: return@submitActivity
                val anchor = view.anchor ?: return@submitActivity
                if (record.id != sessionId || record.state != SessionState.ACTIVE) return@submitActivity
                val now = SystemClock.elapsedRealtime()
                if (now - lastServiceSignal > rules().trustedGapMillis) {
                    finishActive(record, SessionState.PAUSED, EventType.SESSION_PAUSED, "SIGNAL_GAP", lastServiceSignal)
                    stopService()
                    return@submitActivity
                }
                lastServiceSignal = now
                if (now - anchor.millis >= rules().checkpointMillis) {
                    finishActive(record, SessionState.ACTIVE, null, null, now)
                    Log.i(TAG, "checkpoint seconds=${view.record?.seconds()} interactive=$powerOn")
                }
            } catch (error: Exception) {
                Log.w(TAG, "Checkpoint will retry: ${error.javaClass.simpleName}")
            } finally {
                tickPosted.set(false)
            }
        }
        if (submission !is Submission.Accepted) tickPosted.set(false)
    }

    internal fun offerFix(sessionId: String, fix: GridFix) {
        latestFix.set(sessionId to fix)
        if (!fixPosted.compareAndSet(false, true)) return
        val submission = runtime.submitActivity {
            try {
                latestFix.getAndSet(null)?.let { (id, value) -> processFix(id, value) }
            } catch (error: Exception) {
                Log.w(TAG, "Region visit will retry on a fresh fix: ${error.javaClass.simpleName}")
            } finally {
                fixPosted.set(false)
            }
        }
        if (submission !is Submission.Accepted) fixPosted.set(false)
    }

    private fun processFix(sessionId: String, fix: GridFix) {
        val record = view.record ?: return
        if (record.id != sessionId || record.state != SessionState.ACTIVE || view.anchor == null) return
        val now = SystemClock.elapsedRealtime()
        if (view.fix?.let { it.elapsed >= fix.elapsed } == true) return
        val good = gate.good(fix, now)
        view = view.copy(fix = if (good) fix else view.fix, quality = if (good) "GOOD" else "WEAK")
        val visit = gate.offer(fix, now, record.currentRegionId) ?: return
        val updated = record.copy(revision = record.revision + 1, currentRegionId = visit.cell.id)
        persist(record.revision, updated, emptyList(), visit)
        Log.i(TAG, "region visit saved; newRegions=${view.record?.newRegions}")
    }

    private fun start(verificationId: String): NativeReply {
        load()
        val old = view.record
        if (old?.state in setOf(SessionState.ACTIVE, SessionState.PAUSED)) {
            return if (old?.verificationId == verificationId) result(old) else NativeReply("INVALID_STATE", "A session is open")
        }
        prerequisites()?.let { return it }
        // Allow short retries of the same consumed grant if Storage was temporarily unavailable.
        if (nextStartedAt?.let { SystemClock.elapsedRealtime() - it.millis > 30_000L } == true) {
            reservedGrant = null
            nextStartedAt = null
        }
        val grant = reservedGrant?.takeIf { it.id == verificationId } ?: vision.consumeVerification(verificationId)
            ?: return NativeReply("INVALID_STATE", "An unexpired outdoor verification is required")
        if (reservedGrant == null || reservedGrant?.id != grant.id) {
            reservedGrant = grant
            nextStartedAt = clockPoint()
        }
        val start = requireNotNull(nextStartedAt).utc
        val oldRevision = old?.revision ?: 0L
        val id = UUID.nameUUIDFromBytes(("reworld-session:" + grant.id).toByteArray(Charsets.UTF_8)).toString()
        val record = SessionRecord(id, grant.id, grant.status, start, old?.zone ?: ZoneId.systemDefault(),
            SessionState.ACTIVE, oldRevision + 1)
        gate.reset()
        view = view.copy(anchor = null, fix = null, quality = "UNAVAILABLE")
        val started = record.event(EventType.SESSION_STARTED, start, JSONObject().put("verificationStatus", grant.status))
        val committed = persist(oldRevision, record, listOf(started))
        reservedGrant = null
        nextStartedAt = null
        return startService(committed)
    }

    private fun control(id: String, command: String): NativeReply {
        load()
        val record = view.record ?: return NativeReply("INVALID_STATE", "No session")
        if (record.id != id) return NativeReply("INVALID_FIELD", "sessionId")
        val now = SystemClock.elapsedRealtime()
        return when (command) {
            "PAUSE" -> when(record.state) {
                SessionState.ACTIVE -> result(finishActive(record, SessionState.PAUSED, EventType.SESSION_PAUSED, "USER_PAUSED", now))
                SessionState.PAUSED -> result(record)
                else -> NativeReply("INVALID_STATE", "Session cannot pause")
            }
            "RESUME" -> when(record.state) {
                SessionState.PAUSED -> {
                    prerequisites()?.let { return it }
                    val revised = record.copy(state = SessionState.ACTIVE, revision = record.revision + 1, reason = null)
                    val event = revised.event(EventType.SESSION_RESUMED, clockPoint().utc, JSONObject())
                    startService(persist(record.revision, revised, listOf(event)))
                }
                SessionState.ACTIVE -> result(record)
                else -> NativeReply("INVALID_STATE", "Session cannot resume")
            }
            "STOP" -> when (record.state) {
                SessionState.ACTIVE, SessionState.PAUSED -> {
                    // Publish ENDING while the final totals and events commit together.
                    view = view.copy(ending = true)
                    try {
                        val ended = finishActive(record, SessionState.ENDED, EventType.SESSION_ENDED, "USER_STOPPED", now)
                        stopService()
                        Log.i(TAG, "session ended seconds=${ended.seconds()} newRegions=${ended.newRegions}")
                        result(ended)
                    } finally {
                        view = view.copy(ending = false)
                    }
                }
                SessionState.ENDED -> result(record)
                else -> NativeReply("INVALID_STATE", "Session cannot end")
            }
            else -> NativeReply("INVALID_FIELD", "command")
        }
    }

    private fun finishActive(record: SessionRecord, target: SessionState, type: EventType?, reason: String?, now: Long): SessionRecord {
        val advance = ActiveClock.advance(record, view.anchor, now, rules().trustedGapMillis)
        val marker = advance.end?.utc ?: clockPoint().utc
        val after = record.copy(state = target, revision = record.revision + 1, reason = reason,
            millisByDay = advance.totals, ended = marker.takeIf { target == SessionState.ENDED })
        val events = ActiveClock.checkpoints(record, after, advance.completedDays).toMutableList()
        if (type != null) events.add(after.event(type, marker, JSONObject()
            .put("reason", reason ?: JSONObject.NULL).put("activeSeconds", after.seconds())
            .put("newRegions", after.newRegions)))
        val committed = persist(record.revision, after, events)
        if (target != SessionState.ACTIVE) {
            view = view.copy(anchor = null, fix = null, quality = "UNAVAILABLE")
            gate.reset()
        } else view = view.copy(anchor = advance.end)
        return committed
    }

    private fun startService(record: SessionRecord): NativeReply = try {
        app.startForegroundService(Intent(app, ExplorationService::class.java).putExtra("sessionId", record.id))
        result(record)
    } catch (_: RuntimeException) {
        finishActive(record, SessionState.PAUSED, EventType.SESSION_PAUSED, "SERVICE_START_FAILED", SystemClock.elapsedRealtime())
        NativeReply("INVALID_STATE", "Could not start location service. Return to the foreground and resume.")
    }

    private fun stopService() { app.stopService(Intent(app, ExplorationService::class.java)) }

    private fun prerequisites(): NativeReply? {
        val location = app.getSystemService(LocationManager::class.java)
        return when {
            !hasFine() -> NativeReply("PERMISSION_DENIED", "Precise location permission is required")
            !location.isProviderEnabled(LocationManager.GPS_PROVIDER) -> NativeReply("INVALID_STATE", "Turn on system GPS")
            else -> null
        }
    }

    private fun hasFine() = app.checkSelfPermission(Manifest.permission.ACCESS_FINE_LOCATION) == PackageManager.PERMISSION_GRANTED
    private fun clockPoint() = ClockPoint(SystemClock.elapsedRealtime(), Instant.ofEpochMilli(System.currentTimeMillis()))
    private fun fresh(fix: GridFix, now: Long) = now - fix.elapsed in 0..(config?.maxAgeMillis ?: 0)
    private fun result(record: SessionRecord) =
        NativeReply("OK", data = JSONObject().put("sessionId", record.id).put("state", record.state.name))

    private fun rules(): ExplorationRules {
        config?.let { return it }
        val loaded = app.assets.open("ReWorldConfig/exploration.json").bufferedReader()
            .use { ExplorationRules.from(JSONObject(it.readText())) }
        gate = GridGate(loaded)
        config = loaded
        return loaded
    }

    private fun load() {
        if (view.loaded) return
        rules()
        val persisted = await(runtime.sessionRead { it.readSession() })
        if (persisted != null) {
            val recover = ActiveClock.recover(persisted)
            if (recover != persisted) {
                persist(persisted.revision, recover, listOf(recover.event(EventType.SESSION_PAUSED, clockPoint().utc,
                    JSONObject().put("reason", "PROCESS_INTERRUPTED").put("activeSeconds", recover.seconds()))))
            } else view = view.copy(record = persisted)
        }
        view = view.copy(loaded = true)
    }

    private fun offerLoad() {
        if (!loadPosted.compareAndSet(false, true)) return
        val offered = runtime.submitActivity {
            try { load() } finally { loadPosted.set(false) }
        }
        if (offered !is Submission.Accepted) loadPosted.set(false)
    }

    private fun persist(expected: Long, record: SessionRecord, events: List<edu.dku.reworld.reality.EventDraft>,
        visit: RegionVisit? = null): SessionRecord {
        val committed = await(runtime.commitSession(SessionChange(expected, record, events, visit)))
        view = view.copy(record = committed)
        return committed
    }

    private class StorageBusy : IllegalStateException()
    private fun <T> await(request: Submission<T>): T {
        if (request !is Submission.Accepted) throw StorageBusy()
        // This wait is confined to the Activity Worker; the Storage Worker never calls it back synchronously.
        return request.task.completion().toCompletableFuture().get()
    }

    private fun serviceCommand(action: () -> Unit): Boolean = enqueueServiceCommand(40, action)

    private fun enqueueServiceCommand(retries: Int, action: () -> Unit): Boolean = runtime.submitActivity {
        try {
            action()
        } catch (error: Exception) {
            if (error is StorageBusy || error is ExecutionException) retryServiceCommand(retries, action)
            else Log.w(TAG, "Service action: ${error.javaClass.simpleName}")
        }
    } is Submission.Accepted

    // Retry notification/lifecycle changes that entered Activity before Storage became busy.
    private fun retryServiceCommand(retries: Int, action: () -> Unit) {
        if (retries == 0) {
            Log.w(TAG, "Service action could not be persisted")
            return
        }
        serviceRetry.postDelayed({
            if (!enqueueServiceCommand(retries - 1, action)) retryServiceCommand(retries - 1, action)
        }, 250)
    }

    private fun queryRegions(args: JSONObject): NativeReply {
        val supplied = args.opt("bounds")
        val bounds = if (supplied == null || supplied == JSONObject.NULL) null else {
            val b = supplied as? JSONObject ?: return NativeReply("INVALID_FIELD", "bounds")
            val minX = b.opt("minX") as? Int ?: return NativeReply("INVALID_FIELD", "minX")
            val minY = b.opt("minY") as? Int ?: return NativeReply("INVALID_FIELD", "minY")
            val maxX = b.opt("maxX") as? Int ?: return NativeReply("INVALID_FIELD", "maxX")
            val maxY = b.opt("maxY") as? Int ?: return NativeReply("INVALID_FIELD", "maxY")
            if (minX > maxX || minY > maxY) return NativeReply("INVALID_FIELD", "bounds")
            RegionBounds(minX,minY,maxX,maxY)
        }
        return schedule("regions:$bounds") {
            runtime.sessionRead { db -> NativeReply("OK", data = JSONObject().put("snapshot", db.readRegions(bounds))) }
        }
    }

    private fun activityCommand(key: String, action: () -> NativeReply) =
        schedule(key) { runtime.submitActivity {
            try { action() } catch (_: StorageBusy) { NativeReply("BUSY", "Storage queue is full; retry") }
            catch (_: ExecutionException) { NativeReply("STORAGE_ERROR", "Retry the same operation") }
        } }

    @Synchronized
    private fun schedule(key: String, offer: () -> Submission<NativeReply>): NativeReply {
        val prior = commands[key]?.completedResult()
        if (prior != null) {
            if (!prior.isDone) return NativeReply("BUSY", "Operation pending")
            commands.remove(key)
            return try { prior.join() } catch (_: Exception) { NativeReply("STORAGE_ERROR", "Retry the operation") }
        }
        if (commands.size >= 32) {
            val finished = commands.entries.firstOrNull { it.value.completedResult().isDone }
                ?: return NativeReply("BUSY", "Command queue is full")
            commands.remove(finished.key)
        }
        val submission = offer()
        if (submission is Submission.Accepted) commands[key] = submission.task
        return NativeReply("BUSY", "Operation pending or queue full")
    }

    companion object { private const val TAG = "ReWorldWP04" }
}
