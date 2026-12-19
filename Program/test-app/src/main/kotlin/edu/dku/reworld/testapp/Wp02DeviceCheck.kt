package edu.dku.reworld.testapp

import android.content.Context
import android.util.Log
import edu.dku.reworld.reality.EventDraft
import edu.dku.reworld.reality.EventType
import edu.dku.reworld.reality.NativeBridge
import edu.dku.reworld.reality.NativeRuntime
import edu.dku.reworld.reality.Submission
import edu.dku.reworld.reality.Task
import org.json.JSONArray
import org.json.JSONObject
import java.time.Instant
import java.time.LocalDate
import java.util.UUID
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit

/** Runs on the test app's own thread and exercises Android SQLite with synthetic DEBUG input. */
internal object Wp02DeviceCheck {
    private const val TAG = "ReWorldWP02"

    fun run(context: Context): String {
        val runId = UUID.randomUUID().toString()
        val same = draft()
        val remaining = draft()
        val normalBefore = readNormalEvents()



        val workers = withRuntime(context, runId) { runtime ->
            val go = CountDownLatch(1)
            val vision = accepted(runtime.submitVision {
                check(go.await(5, TimeUnit.SECONDS))
                Log.i(TAG, "producer name=${Thread.currentThread().name} id=${Thread.currentThread().id}")
                accepted(runtime.publish(same)).await()
            })
            val activity = accepted(runtime.submitActivity {
                check(go.await(5, TimeUnit.SECONDS))
                Log.i(TAG, "producer name=${Thread.currentThread().name} id=${Thread.currentThread().id}")
                accepted(runtime.publish(same)).await()
            })
            go.countDown()
            val results = listOf(vision.await(), activity.await())
            check(results.map { it.sequence }.distinct() == listOf(1L))
            check(results.count { it.duplicate } == 1)
            check(accepted(runtime.publish(remaining)).await().sequence == 2L)
            check(read(runtime).length() == 2)
            waitFor { runtime.acknowledgeEvents(listOf(same.eventId)).code == "OK" }
            val workers = runtime.diagnostics()
            val workerRows = workers.getJSONArray("workers")
            check((0 until workerRows.length()).map { workerRows.getJSONObject(it).getLong("threadId") }.distinct().size == 3)
            Log.i(TAG, "workers=$workers")
            workers
        }

        withRuntime(context, runId) { reopened ->
            val pending = read(reopened)
            check(pending.length() == 1 && pending.getJSONObject(0).getString("eventId") == remaining.eventId)
            check(pending.getJSONObject(0).getString("mode") == "DEBUG")
            val replay = accepted(reopened.publish(same)).await()
            check(replay.duplicate && replay.sequence == 1L)
            waitFor { reopened.acknowledgeEvents(listOf(same.eventId, remaining.eventId)).code == "OK" }
            check(read(reopened).length() == 0)
            check(accepted(reopened.publish(draft())).await().sequence == 3L)
        }

        // The installed diagnostic app can already contain real NORMAL events from earlier checks.
        check(readNormalEvents() == normalBefore) { "Diagnostic events changed the NORMAL queue" }
        context.deleteDatabase("reworld_check_${runId}_debug.db")
        val result = "SELF_TEST PASS Android SQLite: concurrent duplicate intake, order, ack, reopen, and NORMAL isolation"
        Log.i(TAG, result)
        return "$result\n\n${workers.toString(2)}"
    }

    private inline fun <T> withRuntime(context: Context, name: String, block: (NativeRuntime) -> T): T {
        val runtime = NativeRuntime.openDiagnosticRuntime(context, name)
        try {
            return block(runtime)
        } finally {
            runtime.close()
            runtime.whenClosed().toCompletableFuture().get(10, TimeUnit.SECONDS)
        }
    }

    private fun readNormalEvents(): String {
        var snapshot: String? = null
        waitFor {
            val reply = JSONObject(NativeBridge.request("readPendingEvents", """{"limit":128}"""))
            val code = reply.getString("code")
            check(code == "BUSY" || code == "OK") { "NORMAL JNI read failed: $code" }
            if (code == "OK") snapshot = reply.getJSONObject("data").getJSONArray("events").toString()
            snapshot != null
        }
        return requireNotNull(snapshot)
    }

    private fun read(runtime: NativeRuntime): JSONArray {
        var data: JSONArray? = null
        waitFor {
            val reply = runtime.readPendingEvents(128)
            check(reply.code == "BUSY" || reply.code == "OK") { "Read failed: ${reply.code}" }
            data = reply.data?.getJSONArray("events")
            data != null
        }
        return requireNotNull(data)
    }

    private fun waitFor(condition: () -> Boolean) {
        val deadline = System.nanoTime() + TimeUnit.SECONDS.toNanos(8)
        while (!condition()) {
            check(System.nanoTime() < deadline) { "Async command timed out" }
            Thread.sleep(10)
        }
    }

    private fun draft() = EventDraft(
        UUID.randomUUID().toString(), EventType.ACTIVITY_CHECKPOINT, "10000000-0000-4000-8000-000000000102",
        Instant.parse("2026-12-12T12:00:00Z"), LocalDate.parse("2026-12-12"), JSONObject().put("activeSeconds", 300)
    )

    private fun <T> accepted(value: Submission<T>): Task<T> =
        (value as? Submission.Accepted<T>)?.task ?: error("Task rejected: $value")

    private fun <T> Task<T>.await(): T = completion().toCompletableFuture().get(8, TimeUnit.SECONDS)
}
