package edu.dku.reworld.reality.vision

import android.graphics.Bitmap
import android.graphics.ImageDecoder
import com.google.android.gms.tasks.Task
import com.google.android.gms.tasks.Tasks
import com.google.mlkit.vision.common.InputImage
import com.google.mlkit.vision.label.ImageLabel
import com.google.mlkit.vision.label.ImageLabeling
import com.google.mlkit.vision.label.defaults.ImageLabelerOptions
import java.io.File
import java.security.MessageDigest
import java.util.concurrent.Executor
import java.util.concurrent.TimeUnit
import kotlin.math.roundToInt

internal data class ScannedImage(
    val full: List<ModelLabel>, val center: List<ModelLabel>, val sha: String?, val dHash: Long,
    val elapsedMillis: Long
)

/** ML Kit runs on the Vision Worker. ImageDecoder applies EXIF orientation before crop/hash. */
internal class OnDeviceLabeler(private val rules: VisionRules) {
    private val labeler by lazy {
        ImageLabeling.getClient(ImageLabelerOptions.Builder().setConfidenceThreshold(rules.rawThreshold.toFloat()).build())
    }
    private var unfinished: Task<List<ImageLabel>>? = null
    private var transferredBitmap: Bitmap? = null

    fun scan(file: File, verification: Boolean): ScannedImage {
        // A native task can outlive its UI timeout. Keep its input alive and prohibit overlap.
        check(unfinished?.isComplete != false) { "Previous native inference is still running" }
        unfinished = null
        transferredBitmap = null
        val start = System.nanoTime()
        val whole = ImageDecoder.decodeBitmap(ImageDecoder.createSource(file)) { decoder, info, _ ->
            decoder.allocator = ImageDecoder.ALLOCATOR_SOFTWARE
            val ratio = rules.longEdge.toDouble() / maxOf(info.size.width, info.size.height)
            if (ratio < 1.0) decoder.setTargetSize(
                (info.size.width * ratio).roundToInt().coerceAtLeast(1),
                (info.size.height * ratio).roundToInt().coerceAtLeast(1)
            )
        }
        try {
            val full = infer(whole)
            if (verification) return ScannedImage(full, emptyList(), null, 0, elapsed(start))
            val width = (whole.width * rules.fraction).roundToInt().coerceAtLeast(1)
            val height = (whole.height * rules.fraction).roundToInt().coerceAtLeast(1)
            val crop = Bitmap.createBitmap(whole, (whole.width - width) / 2, (whole.height - height) / 2, width, height)
            val center = try { infer(crop) } finally { if (crop !== whole) recycleOwned(crop) }
            return ScannedImage(full, center, sha256(file), differenceHash(whole), elapsed(start))
        } finally {
            recycleOwned(whole)
        }
    }

    private fun recycleOwned(bitmap: Bitmap) {
        if (bitmap !== transferredBitmap) bitmap.recycle()
    }

    private fun infer(bitmap: Bitmap): List<ModelLabel> {
        val result = labeler.process(InputImage.fromBitmap(bitmap, 0))
        try {
            return Tasks.await(result, rules.timeoutSeconds, TimeUnit.SECONDS)
                .map { ModelLabel(it.index, it.text, it.confidence.toDouble()) }
        } catch (error: Exception) {
            if (!result.isComplete) {
                unfinished = result
                transferredBitmap = bitmap
                result.addOnCompleteListener(Executor { it.run() }) { bitmap.recycle() }
            }
            throw error
        }
    }

    private fun sha256(file: File): String {
        val digest = MessageDigest.getInstance("SHA-256")
        file.inputStream().buffered().use { input ->
            val buffer = ByteArray(8192)
            while (true) {
                val read = input.read(buffer)
                if (read < 0) break
                digest.update(buffer, 0, read)
            }
        }
        return digest.digest().joinToString("") { "%02x".format(it.toInt() and 255) }
    }

    private fun differenceHash(bitmap: Bitmap): Long {
        val sample = Bitmap.createScaledBitmap(bitmap, 9, 8, true)
        try {
            val gray = IntArray(72) { i ->
                val rgb = sample.getPixel(i % 9, i / 9)
                ((rgb shr 16 and 255) * 299 + (rgb shr 8 and 255) * 587 + (rgb and 255) * 114)
            }
            var hash = 0L
            for (y in 0..7) for (x in 0..7)
                if (gray[y * 9 + x] > gray[y * 9 + x + 1]) hash = hash or (1L shl (y * 8 + x))
            return hash
        } finally {
            if (sample !== bitmap) sample.recycle()
        }
    }
    private fun elapsed(start: Long) = TimeUnit.NANOSECONDS.toMillis(System.nanoTime() - start)
}
