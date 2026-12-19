package edu.dku.reworld.reality.exploration

import android.content.Context
import android.content.pm.ApplicationInfo
import android.util.Log
import edu.dku.reworld.reality.EventType
import edu.dku.reworld.reality.NativeRuntime
import edu.dku.reworld.reality.Submission
import org.json.JSONObject
import java.time.Instant
import java.time.ZoneId
import java.util.UUID
import java.util.concurrent.TimeUnit

/** SQLite integration checks are callable only by the standalone debug test package. */
object ExplorationDiagnostics {
    fun run(context: Context): String {
        val app = context.applicationContext
        require(app.packageName == "edu.dku.reworld.testapp" &&
            (app.applicationInfo.flags and ApplicationInfo.FLAG_DEBUGGABLE) != 0)
        val runId = "wp04-" + UUID.randomUUID().toString()
        val visitA = RegionVisit(GridCell(1, 0, 0), Instant.parse("2026-12-12T15:59:59Z"))
        val visitB = RegionVisit(GridCell(1, 1, 0), visitA.utc.plusSeconds(8))
        val start = SessionRecord(UUID.randomUUID().toString(), UUID.randomUUID().toString(), "MODEL_SUPPORTED",
            visitA.utc.minusSeconds(2), ZoneId.of("Asia/Shanghai"), SessionState.ACTIVE, 1)
        var runtime = NativeRuntime.openDiagnosticRuntime(app, runId)
        try {
            val started = start.event(EventType.SESSION_STARTED, start.started,
                JSONObject().put("verificationStatus", start.verificationStatus))
            val s1 = await(runtime.commitSession(SessionChange(0, start, listOf(started))))
            val v1 = SessionChange(s1.revision, s1.copy(revision = 2, currentRegionId = visitA.cell.id), emptyList(), visitA)
            val s2 = await(runtime.commitSession(v1))
            check(await(runtime.commitSession(v1)) == s2) // Retry the identical transaction.
            val v2 = SessionChange(s2.revision, s2.copy(revision = 3, currentRegionId = visitB.cell.id), emptyList(), visitB)
            val s3 = await(runtime.commitSession(v2))
            val v3 = SessionChange(s3.revision, s3.copy(revision = 4, currentRegionId = visitA.cell.id), emptyList(),
                visitA.copy(utc = visitB.utc.plusSeconds(8)))
            val s4 = await(runtime.commitSession(v3))
            check(s4.newRegions == 2)
            close(runtime)

            runtime = NativeRuntime.openDiagnosticRuntime(app, runId)
            val recovered = requireNotNull(await(runtime.sessionRead { it.readSession() }))
            check(recovered == s4 && ActiveClock.recover(recovered).state == SessionState.PAUSED)
            val region = await(runtime.sessionRead { it.readRegions(RegionBounds(0, 0, 0, 0)) })
            check(region.getLong("totalVisited") == 2L && region.getJSONArray("records").length() == 1)
            check(region.getJSONArray("records").getJSONObject(0).getLong("visitCount") == 2L)
            val events = requireNotNull(runtime.readPendingEvents(128).data).getJSONArray("events")
            check(events.length() == 3)
            check((0 until events.length()).all { events.getJSONObject(it).getString("mode") == "DEBUG" })
            val note = "SELF_TEST PASS SQLite: two cells, entry replay/revisit, viewport, reopen, and DEBUG event isolation"
            Log.i("ReWorldWP04Test", note)
            return note
        } finally {
            close(runtime)
            app.deleteDatabase("reworld_check_${runId}_debug.db")
        }
    }

    private fun <T> await(request: Submission<T>): T =
        (request as Submission.Accepted<T>).task.completion().toCompletableFuture().get(10, TimeUnit.SECONDS)

    private fun close(runtime: NativeRuntime) {
        runtime.close()
        runtime.whenClosed().toCompletableFuture().get(10, TimeUnit.SECONDS)
    }
}
