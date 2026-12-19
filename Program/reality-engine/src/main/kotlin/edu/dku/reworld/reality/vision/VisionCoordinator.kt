package edu.dku.reworld.reality.vision

import android.content.Context
import android.content.Intent
import android.content.pm.ApplicationInfo
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.util.Log
import edu.dku.reworld.reality.NativeReply
import edu.dku.reworld.reality.NativeRuntime
import edu.dku.reworld.reality.Submission
import edu.dku.reworld.reality.Task
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.io.FileOutputStream
import java.time.Instant
import java.time.ZoneId
import java.util.UUID
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.CompletionException

/** Holds only in-flight UI state; SQLite is the canonical journal and event source. */
class VisionCoordinator internal constructor(
    private val app: Context, private val runtime: NativeRuntime
) {
    data class VerificationGrant(val id: String, val status: String)

    private data class Capture(
        val id: String, val verification: Boolean, var state: String = "OPENING",
        var capturedAt: CapturedAt? = null, var scan: ScannedImage? = null,
        var candidates: List<Candidate> = emptyList(), var tags: List<String> = emptyList(),
        var evidence: OutdoorEvidence? = null, var fallbackAllowed: Boolean = false,
        var diagnosticScores: List<Candidate> = emptyList(),
        var selected: Candidate? = null, var result: JSONObject? = null
    )
    private data class Grant(val value: VerificationGrant, val expires: Long)

    @Volatile private var sessions: VisionSessionAccess? = null
    @Volatile internal var frameFraction = 0.6f
        private set
    private val main = Handler(Looper.getMainLooper())
    private val rules by lazy(LazyThreadSafetyMode.NONE) {
        app.assets.open("ReWorldConfig/vision.json").bufferedReader().use {
            VisionRules(JSONObject(it.readText()), diagnostic = diagnosticMode())
        }
    }
    private val labeler by lazy(LazyThreadSafetyMode.NONE) { OnDeviceLabeler(rules) }
    private val captures = LinkedHashMap<String, Capture>()
    private val journalRequests = LinkedHashMap<String, Task<NativeReply>>()
    private var activeId: String? = null
    private var grant: Grant? = null
    private var uncertainCount = 0

    fun useSessionAccess(source: VisionSessionAccess) { sessions = source }

    /** Use once from WP04. A grant authorizes session startup only and never produces a reward event. */
    @Synchronized
    fun consumeVerification(verificationId: String): VerificationGrant? {
        val value = grant ?: return null
        if (value.value.id != verificationId || SystemClock.elapsedRealtime() >= value.expires) return null
        grant = null
        return value.value
    }

    internal fun register() {
        runtime.register("beginVerificationCapture") { beginVerificationCapture() }
        runtime.register("captureDiscovery") { captureDiscovery() }
        runtime.register("getCaptureStatus") { status(it.optString("captureId")) }
        runtime.register("confirmCandidate") { confirm(it.optString("captureId"), it.optString("essence")) }
        runtime.register("confirmOutdoor") { confirmOutdoor(it.optString("captureId")) }
        runtime.register("cancelCapture") { cancel(it.optString("captureId")) }
        runtime.register("getDiscoveryRecords", ::journal)
        runtime.register("deleteDiscoveryMedia") { removeMedia(it.optString("captureId")) }
    }

    @Synchronized fun verificationInProgress() = activeId?.let { captures[it]?.verification } == true

    fun beginVerificationCapture(): NativeReply = begin(true)
    fun captureDiscovery(): NativeReply = begin(false)

    @Synchronized
    private fun begin(verification: Boolean): NativeReply {
        if (activeId != null) return NativeReply("BUSY", "Another capture is open")
        if (!verification && sessions?.activeForCapture() == null)
            return NativeReply("INVALID_STATE", "An active exploration session is required")
        if (verification && sessions?.mayBeginVerification() == false)
            return NativeReply("INVALID_STATE", "Finish the current session first")
        if (verification) grant = null
        val capture = Capture(UUID.randomUUID().toString(), verification)
        activeId = capture.id
        if (captures.size >= 24) captures.remove(captures.keys.first())
        captures[capture.id] = capture
        val prepared = runtime.submitVision {
            frameFraction = rules.fraction.toFloat()
            // Only old temporary camera files are eligible for cache cleanup.
            val directory = File(app.cacheDir, "reworld-captures")
            val cutoff = System.currentTimeMillis() - 86_400_000L
            directory.listFiles()?.filter { it.isFile && it.lastModified() < cutoff }?.forEach { it.delete() }
        } as? Submission.Accepted ?: run {
            finish(capture, "BUSY")
            return NativeReply("BUSY", "Vision queue is full")
        }
        prepared.task.completion().whenComplete { _, error ->
            main.post {
                if (error != null) fail(capture.id, "CAMERA_ERROR")
                else if (mayOpen(capture.id)) {
                    windows[capture.id] = this
                    try {
                        app.startActivity(Intent(app, VisionCameraActivity::class.java)
                            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK).putExtra("captureId", capture.id))
                    } catch (failure: RuntimeException) {
                        fail(capture.id, "CAMERA_ERROR")
                    }
                }
            }
        }
        return NativeReply("OK", data = JSONObject().put("captureId", capture.id))
    }

    @Synchronized private fun mayOpen(id: String) = activeId == id && captures[id]?.state == "OPENING"
    internal fun diagnosticMode() = runtime.mode.name == "DEBUG"
    @Synchronized internal fun isVerification(id: String) = captures[id]?.verification == true

    /** Bind session ID, time zone, and available location when the user presses the shutter. */
    @Synchronized internal fun expose(id: String): Boolean {
        val capture = captures[id] ?: return false
        if (activeId != id || capture.state != "OPENING") return false
        if (!capture.verification) {
            val current = sessions?.activeForCapture() ?: run {
                finish(capture, "INVALID_STATE")
                return false
            }
            val now = Instant.now()
            capture.capturedAt = CapturedAt(current, now, now.atZone(current.zone).toLocalDate())
        }
        capture.state = "CAPTURING"
        return true
    }

    internal fun temporary(id: String): File =
        File(File(app.cacheDir, "reworld-captures"), "$id.jpg")

    private fun media(id: String): File = File(File(app.filesDir, "discoveries"), "$id.jpg")

    internal fun acceptPhoto(id: String) {
        val verification = synchronized(this) {
            val current = captures[id]
            if (current?.state != "CAPTURING") return@synchronized null
            current.state = "ANALYZING"
            current.verification
        }
        if (verification == null) {
            temporary(id).delete()
            return
        }
        val offered = runtime.submitVision { labeler.scan(temporary(id), verification) }
        if (offered !is Submission.Accepted) {
            fail(id, "BUSY")
            temporary(id).delete()
            return
        }
        offered.task.completion().whenComplete { scan, error ->
            if (error != null) {
                Log.w(TAG, "Inference failed: ${error.cause?.javaClass?.simpleName ?: error.javaClass.simpleName}")
                fail(id, "ANALYSIS_ERROR")
                temporary(id).delete()
            } else {
                applyScan(id, scan)
                val remove = synchronized(this) {
                    val value = captures[id]
                    verification || value == null || value.state in setOf("CANCELED", "NO_CANDIDATE")
                }
                if (remove) temporary(id).delete()
            }
        }
    }

    @Synchronized
    private fun applyScan(id: String, scan: ScannedImage) {
        val capture = captures[id] ?: return
        if (capture.state != "ANALYZING") return
        capture.scan = scan
        if (capture.verification) {
            val evidence = rules.outdoor(scan.full)
            capture.evidence = evidence
            when (evidence.decision) {
                OutdoorDecision.ACCEPT -> issueGrant(capture, "MODEL_SUPPORTED")
                OutdoorDecision.REJECT -> {
                    uncertainCount = 0
                    finish(capture, "REJECTED")
                }
                OutdoorDecision.UNCERTAIN -> {
                    uncertainCount++
                    capture.fallbackAllowed = uncertainCount >= 2
                    if (capture.fallbackAllowed) capture.state = "OUTDOOR_CONFIRMATION"
                    else finish(capture, "RETAKE_REQUIRED")
                }
            }
        } else {
            capture.tags = rules.contextTags(scan.full, scan.center)
            capture.candidates = rules.candidates(scan.full, scan.center)
            when (capture.candidates.size) {
                0 -> finish(capture, "NO_CANDIDATE")
                1 -> capture.state = "MATCH"
                else -> capture.state = "PENDING_CONFIRMATION"
            }
            if (diagnosticMode()) {
                capture.diagnosticScores = rules.scores(scan.full, scan.center)
                val scored = capture.diagnosticScores.joinToString(",") {
                    "${it.essence}=${"%.3f".format(java.util.Locale.ROOT, it.score)}"
                }
                Log.i(TAG, "weighted=$scored eligible=${capture.candidates.map { it.essence }}")
            }
        }
        // Capture diagnostics contain labels and scores, without EXIF, coordinates, or media paths.
        Log.i(TAG, "mode=${runtime.mode} kind=${if (capture.verification) "VERIFY" else "DISCOVERY"} state=${capture.state} elapsedMs=${scan.elapsedMillis}")
        if (diagnosticMode()) {
            for (label in scan.full) Log.i(TAG, "full=${label.json()}")
            for (label in scan.center) Log.i(TAG, "center=${label.json()}")
        }
    }

    @Synchronized
    internal fun confirmOutdoor(id: String): NativeReply {
        val capture = captures[id] ?: return NativeReply("INVALID_FIELD", "captureId")
        if (capture.state != "OUTDOOR_CONFIRMATION" || !capture.fallbackAllowed)
            return NativeReply("INVALID_STATE", "Outdoor confirmation is unavailable")
        issueGrant(capture, "USER_CONFIRMED")
        return status(id)
    }

    private fun issueGrant(capture: Capture, status: String) {
        val value = VerificationGrant(capture.id, status)
        grant = Grant(value, SystemClock.elapsedRealtime() + rules.grantSeconds * 1000)
        capture.result = JSONObject().put("verificationId", value.id).put("verificationStatus", value.status)
        uncertainCount = 0
        finish(capture, "VERIFIED")
    }

    @Synchronized
    internal fun confirm(id: String, essence: String): NativeReply {
        val capture = captures[id] ?: return NativeReply("INVALID_FIELD", "captureId")
        if (capture.state == "CONFIRMED" && capture.selected?.essence?.name == essence) return status(id)
        if (capture.state == "SAVING") return NativeReply("BUSY", "Saving discovery")
        if (capture.state !in setOf("MATCH", "PENDING_CONFIRMATION", "STORAGE_ERROR"))
            return NativeReply("INVALID_STATE", "Capture is not awaiting a choice")
        val choice = capture.candidates.firstOrNull { it.essence.name == essence }
            ?: return NativeReply("INVALID_FIELD", "essence is not an eligible candidate")
        if (capture.selected != null && capture.selected != choice)
            return NativeReply("INVALID_FIELD", "Keep the original choice when retrying storage")
        val snapshot = capture.capturedAt ?: return NativeReply("INVALID_STATE", "Missing shutter context")
        if (capture.selected == null && sessions?.canAssociateCapturedPhoto(snapshot.session.sessionId) != true)
            return NativeReply("INVALID_STATE", "Session cannot be associated")
        val draft = DiscoveryDraft(id, snapshot, requireNotNull(capture.scan), choice, capture.candidates, capture.tags)
        val result = runtime.commitDiscovery(draft, rules) {
            val target = media(id)
            val source = temporary(id)
            if (!target.exists()) {
                check(target.parentFile?.let { it.isDirectory || it.mkdirs() } == true)
                // Cache and files are app-private on the same device filesystem.
                check(source.isFile) { "Capture file missing" }
                FileOutputStream(source, true).use { it.fd.sync() }
                check(source.renameTo(target)) { "Cannot move discovery into private storage" }
            }
        }
        if (result !is Submission.Accepted) return NativeReply("BUSY", "Event storage queue is full")
        capture.state = "SAVING"
        capture.selected = choice
        result.task.completion().whenComplete { record, failure ->
            synchronized(this) {
                if (failure != null) capture.state = "STORAGE_ERROR"
                else {
                    capture.result = record
                    finish(capture, "CONFIRMED")
                    Log.i(TAG, "mode=${runtime.mode} discovery committed duplicate=${record.optString("duplicateStatus")}")
                }
            }
        }
        return NativeReply("OK", data = JSONObject().put("captureId", id))
    }

    @Synchronized
    fun status(id: String): NativeReply {
        val capture = captures[id] ?: return NativeReply("INVALID_FIELD", "captureId")
        val data = JSONObject().put("captureId", id).put("state", capture.state)
            .put("mode", runtime.mode.name).put("candidates", JSONArray(capture.candidates.map(Candidate::json)))
        capture.evidence?.let {
            data.put("outdoorEvidence", JSONObject().put("decision", it.decision.name)
                .put("outdoorScore", it.outdoor).put("indoorScore", it.indoor))
        }
        capture.scan?.let {
            data.put("elapsedMs", it.elapsedMillis).put("fullLabels", JSONArray(it.full.map(ModelLabel::json)))
                .put("centerLabels", JSONArray(it.center.map(ModelLabel::json)))
        }
        if (capture.diagnosticScores.isNotEmpty())
            data.put("elementScores", JSONArray(capture.diagnosticScores.map(Candidate::json)))
        capture.result?.let { data.put("result", JSONObject(it.toString())) }
        return NativeReply("OK", data = data)
    }

    internal fun cancel(id: String): NativeReply {
        var deleteNow = false
        val result = synchronized(this) {
            val capture = captures[id] ?: return@synchronized NativeReply("INVALID_FIELD", "captureId")
            if (capture.state == "SAVING") return@synchronized NativeReply("BUSY", "Saving discovery")
            // The JPEG callback or Vision Worker releases its file after in-flight work ends.
            deleteNow = capture.state !in setOf("CAPTURING", "ANALYZING")
            if (activeId == id) finish(capture, "CANCELED")
            NativeReply("OK", data = JSONObject().put("captureId", id))
        }
        if (deleteNow) temporary(id).delete()
        return result
    }

    @Synchronized internal fun fail(id: String, state: String) {
        if (activeId == id) captures[id]?.let { finish(it, state) }
    }

    private fun finish(capture: Capture, state: String) {
        capture.state = state
        if (activeId == capture.id) activeId = null
        windows.remove(capture.id)
    }

    fun journal(args: JSONObject): NativeReply {
        val limit = args.opt("limit") as? Int ?: return NativeReply("INVALID_FIELD", "limit")
        if (limit !in 1..128) return NativeReply("INVALID_FIELD", "limit")
        val cursor = if (args.isNull("cursor")) null else (args.opt("cursor") as? String)?.toLongOrNull()
            ?.takeIf { it > 0 } ?: return NativeReply("INVALID_FIELD", "cursor")
        return async("page:$limit:$cursor") { db -> NativeReply("OK", data = db.discoveryPage(limit, cursor)) }
    }

    fun removeMedia(id: String): NativeReply {
        if (!ID.matches(id)) return NativeReply("INVALID_FIELD", "captureId")
        return async("delete:$id") { db ->
            if (!db.markDiscoveryMediaRemoved(id)) NativeReply("INVALID_FIELD", "captureId")
            else {
                val photo = media(id)
                if (photo.exists() && !photo.delete()) NativeReply("STORAGE_ERROR", "Retry removing the photo")
                else NativeReply("OK", data = JSONObject().put("captureId", id))
            }
        }
    }

    @Synchronized
    private fun async(key: String, operation: (edu.dku.reworld.reality.SqliteEventStore) -> NativeReply): NativeReply {
        val prior = journalRequests[key]?.completedResult()
        if (prior != null) {
            if (!prior.isDone) return NativeReply("BUSY", "Storage operation pending")
            journalRequests.remove(key)
            return try { prior.join() } catch (_: CompletionException) { NativeReply("STORAGE_ERROR") }
        }
        if (journalRequests.size >= 32) {
            val oldest = journalRequests.entries.firstOrNull { it.value.completedResult().isDone }
                ?: return NativeReply("BUSY", "Storage command queue is full")
            journalRequests.remove(oldest.key)
        }
        val submitted = runtime.discoveryStore(operation)
        if (submitted is Submission.Accepted) journalRequests[key] = submitted.task
        return NativeReply("BUSY", "Storage operation pending or queue full")
    }

    companion object {
        private const val TAG = "ReWorldWP03"
        private val ID = Regex("^[0-9a-f-]{36}$")
        internal val windows = ConcurrentHashMap<String, VisionCoordinator>()
        private var diagnosticInstance: VisionCoordinator? = null

        /** The standalone debuggable package may supply a simulated session; its actual photos stay DEBUG. */
        @Synchronized
        fun diagnostic(context: Context): VisionCoordinator {
            val app = context.applicationContext
            require(app.packageName == "edu.dku.reworld.testapp" &&
                (app.applicationInfo.flags and ApplicationInfo.FLAG_DEBUGGABLE) != 0)
            return diagnosticInstance ?: VisionCoordinator(app, NativeRuntime.openDiagnosticRuntime(app, "vision")).apply {
                val session = ActiveVisionSession(UUID.randomUUID().toString(), ZoneId.systemDefault())
                useSessionAccess(object : VisionSessionAccess {
                    override fun activeForCapture() = session
                    override fun canAssociateCapturedPhoto(sessionId: String) = sessionId == session.sessionId
                })
            }.also { diagnosticInstance = it }
        }
    }
}
