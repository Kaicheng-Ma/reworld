package edu.dku.reworld.reality

import org.json.JSONObject
import java.util.concurrent.ArrayBlockingQueue
import java.util.concurrent.Callable
import java.util.concurrent.CancellationException
import java.util.concurrent.CompletableFuture
import java.util.concurrent.CompletionStage
import java.util.concurrent.ExecutionException
import java.util.concurrent.FutureTask
import java.util.concurrent.RejectedExecutionException
import java.util.concurrent.ThreadPoolExecutor
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicReference

sealed interface Submission<out T> {
    data class Accepted<T>(val task: Task<T>) : Submission<T>
    data object Busy : Submission<Nothing>
    data object Closed : Submission<Nothing>
}

class Task<T> internal constructor(
    private val result: CompletableFuture<T>,
    private val cancelTask: () -> Boolean
) {
    fun completion(): CompletionStage<T> = result.thenApply { it }
    fun cancel(): Boolean = cancelTask()
    internal fun completedResult(): CompletableFuture<T> = result
}

/** One named thread consumes a bounded, blocking FIFO. Capacity counts waiting work only. */
internal class WorkQueue(
    private val name: String,
    private val capacity: Int,
    private val allowActiveCancellation: Boolean = true,
    private val onExit: () -> Unit = {}
) {
    private data class Stats(
        val processing: Boolean = false,
        val taskCount: Long = 0,
        val errorCount: Long = 0,
        val lastDurationMs: Long? = null,
        val lastError: String? = null
    )

    private val stats = AtomicReference(Stats())
    private val worker = AtomicReference<Thread>()
    private val stopped = CompletableFuture<Unit>()
    private val executor = ThreadPoolExecutor(
        1, 1, 0, TimeUnit.MILLISECONDS, ArrayBlockingQueue(capacity)
    ) { run ->
        Thread({
            try {
                run.run()
            } finally {
                try {
                    onExit()
                    stopped.complete(Unit)
                } catch (error: Throwable) {
                    stopped.completeExceptionally(error)
                }
            }
        }, name).also(worker::set)
    }

    init {
        executor.prestartCoreThread()
    }

    fun <T> submit(action: () -> T): Submission<T> {
        val delivered = CompletableFuture<T>()
        val task = object : FutureTask<T>(Callable {
            val start = System.nanoTime()
            stats.updateAndGet { it.copy(processing = true) }
            var errorKind: String? = null
            try {
                action()
            } catch (error: Throwable) {
                // Intentional task cancellation is a control outcome, not a worker failure.
                if (error !is CancellationException && error !is InterruptedException)
                    errorKind = error.javaClass.simpleName
                throw error
            } finally {
                val millis = TimeUnit.NANOSECONDS.toMillis(System.nanoTime() - start)
                stats.updateAndGet {
                    Stats(
                        taskCount = it.taskCount + 1,
                        errorCount = it.errorCount + if (errorKind == null) 0 else 1,
                        lastDurationMs = millis,
                        lastError = errorKind
                    )
                }
            }
        }) {
            override fun done() {
                try {
                    delivered.complete(get())
                } catch (error: ExecutionException) {
                    delivered.completeExceptionally(error.cause ?: error)
                } catch (error: CancellationException) {
                    delivered.completeExceptionally(error)
                }
            }
        }
        try {
            executor.execute(task)
        } catch (_: RejectedExecutionException) {
            return if (executor.isShutdown) Submission.Closed else Submission.Busy
        }
        return Submission.Accepted(Task(delivered) {
            if (executor.remove(task)) task.cancel(false)
            else allowActiveCancellation && task.cancel(true)
        })
    }

    /** Shutdown drains accepted work; storage cleanup remains on its owning thread. */
    fun close(): CompletableFuture<Unit> {
        executor.shutdown()
        return stopped
    }

    fun diagnostics(): JSONObject {
        val current = stats.get()
        val state = when {
            stopped.isDone -> "Stopped"
            current.processing -> "Processing"
            else -> "Waiting"
        }
        return JSONObject()
            .put("name", name)
            .put("threadId", worker.get()?.id ?: JSONObject.NULL)
            .put("state", state)
            .put("taskCount", current.taskCount)
            .put("errorCount", current.errorCount)
            .put("queueDepth", executor.queue.size)
            .put("queueCapacity", capacity)
            .put("lastDurationMs", current.lastDurationMs ?: JSONObject.NULL)
            .put("lastError", current.lastError ?: JSONObject.NULL)
    }
}
