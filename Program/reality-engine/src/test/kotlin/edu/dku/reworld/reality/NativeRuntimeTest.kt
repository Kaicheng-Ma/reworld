package edu.dku.reworld.reality

import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test
import java.io.IOException
import java.time.Instant
import java.time.LocalDate
import java.util.UUID
import java.util.concurrent.CountDownLatch
import java.util.concurrent.ExecutionException
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean

class NativeRuntimeTest {
    @Test fun boundedWorkersCancelAndKeepControlIndependent() {
        val runtime = NativeRuntime(RealityMode.NORMAL) { FakeStore() }
        val entered = CountDownLatch(1)
        val release = CountDownLatch(1)
        try {
            val active = accepted(runtime.submitVision { entered.countDown(); release.await() })
            assertTrue(entered.await(2, TimeUnit.SECONDS))
            val cancelMe = accepted(runtime.submitVision { fail("Canceled task executed") })
            val queued = accepted(runtime.submitVision { Thread.currentThread().name })
            assertEquals(Submission.Busy, runtime.submitVision { error("overflow executed") })
            val workers = runtime.diagnostics().getJSONArray("workers")
            assertEquals(2, workers.getJSONObject(0).getInt("queueDepth"))
            assertEquals("Processing", workers.getJSONObject(0).getString("state"))
            assertEquals(3, (0 until 3).map { workers.getJSONObject(it).getLong("threadId") }.distinct().size)
            val activity = accepted(runtime.submitActivity { Thread.currentThread().name })
            assertEquals("ReWorld-Activity", activity.await())
            assertTrue(cancelMe.cancel())
            assertEquals(1, runtime.diagnostics().getJSONArray("workers").getJSONObject(0).getInt("queueDepth"))
            release.countDown()
            active.await()
            assertEquals("ReWorld-Vision", queued.await())
            assertEquals(Submission.Accepted::class, runtime.publish(draft())::class)
        } finally {
            release.countDown()
            shutdown(runtime)
        }
        assertEquals(Submission.Closed, runtime.submitVision { error("closed") })
    }

    @Test fun storageFailureDoesNotExposeUncommittedPayloadAndRetries() {
        val store = FakeStore()
        val runtime = NativeRuntime(RealityMode.NORMAL) { store }
        try {
            eventually { runtime.readPendingEvents(10).code == "OK" }
            val draft = draft()
            store.fail.set(true)
            val failed = accepted(runtime.publish(draft))
            val error = assertThrows(ExecutionException::class.java) { failed.await() }
            assertTrue(error.cause is IOException)
            val read = runtime.readPendingEvents(10)
            assertTrue(read.code in setOf("STORAGE_ERROR", "BUSY"))
            eventually { runtime.readPendingEvents(10).code == "OK" }
            assertEquals(0, runtime.readPendingEvents(10).data!!.getJSONArray("events").length())

            assertEquals(1, accepted(runtime.publish(draft)).await().sequence.toInt())
            assertTrue(accepted(runtime.publish(draft)).await().duplicate)
            store.fail.set(true)
            assertEquals("BUSY", runtime.acknowledgeEvents(listOf(draft.eventId)).code)
            eventually { runtime.acknowledgeEvents(listOf(draft.eventId)).code == "STORAGE_ERROR" }
            eventually { runtime.readPendingEvents(10).code == "OK" }
            assertEquals(1, runtime.readPendingEvents(10).data!!.getJSONArray("events").length())
            eventually { runtime.acknowledgeEvents(listOf(draft.eventId)).code == "OK" }
            eventually { runtime.acknowledgeEvents(listOf(draft.eventId)).code == "OK" }
            assertEquals(0, runtime.readPendingEvents(10).data!!.getJSONArray("events").length())
        } finally {
            shutdown(runtime)
        }
    }

    @Test fun workerErrorTotalSurvivesLaterSuccessAndIgnoresCancellation() {
        val queue = WorkQueue("diagnostic-test", 2)
        try {
            assertThrows(ExecutionException::class.java) {
                accepted(queue.submit { throw IOException("injected") }).await()
            }
            assertEquals(1L, queue.diagnostics().getLong("errorCount"))
            assertEquals("IOException", queue.diagnostics().getString("lastError"))
            assertEquals("ok", accepted(queue.submit { "ok" }).await())
            assertThrows(ExecutionException::class.java) {
                accepted(queue.submit { throw java.util.concurrent.CancellationException() }).await()
            }
            val stats = queue.diagnostics()
            assertEquals(3L, stats.getLong("taskCount"))
            assertEquals(1L, stats.getLong("errorCount"))
            assertTrue(stats.isNull("lastError"))
        } finally {
            queue.close().get(5, TimeUnit.SECONDS)
        }
    }

    @Test fun activityAndStorageQueuesDoNotDropAcceptedWork() {
        val entered = CountDownLatch(1)
        val release = CountDownLatch(1)
        val active = CountDownLatch(1)
        val releaseActivity = CountDownLatch(1)
        val store = FakeStore()
        val runtime = NativeRuntime(RealityMode.NORMAL) {
            entered.countDown()
            check(release.await(5, TimeUnit.SECONDS))
            store
        }
        try {
            assertTrue(entered.await(2, TimeUnit.SECONDS))
            accepted(runtime.submitActivity { active.countDown(); releaseActivity.await() })
            assertTrue(active.await(2, TimeUnit.SECONDS))
            repeat(64) { accepted(runtime.submitActivity { Unit }) }
            assertEquals(Submission.Busy, runtime.submitActivity { Unit })
            val events = (1..128).map { accepted(runtime.publish(draft())) }
            val retry = draft()
            assertEquals(Submission.Busy, runtime.publish(retry))
            release.countDown()
            releaseActivity.countDown()
            assertEquals((1..128).map(Int::toLong), events.map { it.await().sequence })
            assertEquals(129L, accepted(runtime.publish(retry)).await().sequence)
            assertEquals(128, runtime.readPendingEvents(128).data!!.getJSONArray("events").length())
        } finally {
            release.countDown()
            releaseActivity.countDown()
            shutdown(runtime)
        }
        assertTrue(store.closed)
    }

    @Test fun bridgeInitializationIsIdempotentAndDelegatesOnlyKnownHandlers() {
        var calls = 0
        val host = BridgeHost { calls++; NativeRuntime(RealityMode.NORMAL) { FakeStore() } }
        val normal = """{"schemaVersion":1,"mode":"NORMAL"}"""
        try {
            assertEquals("INVALID_STATE", host.request("readPendingEvents", """{"limit":10}""").code)
            assertEquals("INVALID_FIELD", host.request("initialize", """{"schemaVersion":1,"mode":"DEBUG"}""").code)
            repeat(2) { assertEquals("OK", host.request("initialize", normal).code) }
            assertEquals(1, calls)
            assertEquals("NOT_IMPLEMENTED", host.request("captureDiscovery", "{}").code)
            host.runtime!!.register("captureDiscovery") { NativeReply("BUSY", "test registration") }
            assertEquals("BUSY", host.request("captureDiscovery", "{}").code)
            assertThrows(IllegalArgumentException::class.java) {
                host.runtime!!.register("readPendingEvents") { NativeReply("OK") }
            }
            assertEquals("INVALID_FIELD", host.request("readPendingEvents", """{"limit":129}""").code)
            eventually { host.request("readPendingEvents", """{"limit":10}""").code == "OK" }
            assertEquals("OK", host.request("getDiagnostics", "{}").code)
        } finally {
            host.runtime?.let(::shutdown)
        }
    }

    private fun draft() = EventDraft(
        UUID.randomUUID().toString(), EventType.ACTIVITY_CHECKPOINT, "10000000-0000-4000-8000-000000000101",
        Instant.parse("2026-12-12T12:00:00Z"), LocalDate.parse("2026-12-12"), JSONObject().put("activeSeconds", 300)
    )

    private fun <T> accepted(value: Submission<T>): Task<T> = (value as Submission.Accepted<T>).task
    private fun <T> Task<T>.await(): T = completion().toCompletableFuture().get(5, TimeUnit.SECONDS)
    private fun shutdown(runtime: NativeRuntime) {
        runtime.close()
        runtime.whenClosed().toCompletableFuture().get(5, TimeUnit.SECONDS)
    }
    private fun eventually(check: () -> Boolean) {
        val deadline = System.nanoTime() + TimeUnit.SECONDS.toNanos(4)
        while (!check()) {
            assertTrue("Command did not complete", System.nanoTime() < deadline)
            Thread.sleep(5)
        }
    }

    /** An injectable I/O fault proves the runtime never publishes a failed transaction as success. */
    private class FakeStore : EventStore {
        private val records = LinkedHashMap<String, Pair<Long, String>>()
        private val acked = HashSet<String>()
        val fail = AtomicBoolean()
        var closed = false
        override fun pending(): Page {
            val items = records.filterKeys { it !in acked }.values.map { it.second }
            return Page(items.take(128), items.size.toLong())
        }
        override fun publish(draft: EventDraft): CommittedEvent {
            maybeFail()
            val old = records[draft.eventId]
            val id = old?.first ?: records.size + 1L
            if (old == null) records[draft.eventId] = id to draft.wire(RealityMode.NORMAL, id).toString()
            return CommittedEvent(PublishReceipt(draft.eventId, id, old != null), pending())
        }
        override fun ack(ids: List<String>): Page {
            maybeFail()
            acked.addAll(ids.filter(records::containsKey))
            return pending()
        }
        override fun close() { closed = true }
        private fun maybeFail() {
            if (fail.getAndSet(false)) throw IOException("Injected storage failure")
        }
    }
}
