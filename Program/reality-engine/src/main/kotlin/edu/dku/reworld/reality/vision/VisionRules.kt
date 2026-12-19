package edu.dku.reworld.reality.vision

import edu.dku.reworld.reality.DuplicateStatus
import edu.dku.reworld.reality.Essence
import org.json.JSONArray
import org.json.JSONObject
import kotlin.math.*

data class ModelLabel(val index: Int, val text: String, val score: Double) {
    fun json() = JSONObject().put("index", index).put("label", text).put("confidence", score)
}

data class Candidate(val essence: Essence, val score: Double) {
    fun json() = JSONObject().put("essence", essence.name).put("score", score)
}

enum class OutdoorDecision { ACCEPT, REJECT, UNCERTAIN }
data class OutdoorEvidence(val decision: OutdoorDecision, val outdoor: Double, val indoor: Double)

data class CaptureLocation(val latitude: Double, val longitude: Double, val accuracyMeters: Float) {
    internal fun usable(limit: Double): Boolean =
        latitude in -90.0..90.0 && longitude in -180.0..180.0 && accuracyMeters > 0 && accuracyMeters <= limit

    internal fun distance(other: CaptureLocation): Double {
        val lat1 = Math.toRadians(latitude)
        val lat2 = Math.toRadians(other.latitude)
        val dLat = lat2 - lat1
        val dLng = Math.toRadians(other.longitude - longitude)
        val a = sin(dLat / 2).pow(2) + cos(lat1) * cos(lat2) * sin(dLng / 2).pow(2)
        return 12_742_000.0 * asin(sqrt(a.coerceIn(0.0, 1.0)))
    }
}

internal data class Fingerprint(
    val sha: String, val difference: Long, val capturedMillis: Long,
    val essence: Essence, val location: CaptureLocation?
)

/** Versioned scoring and evidence rules, independent of CameraX and ML Kit. */
internal class VisionRules(config: JSONObject, diagnostic: Boolean = false) {
    val longEdge = config.getInt("inputLongEdgePixels")
    val fraction = config.getDouble("centerFraction")
    // Keep weaker label readings available for the standalone diagnostic session.
    val rawThreshold = config.getDouble("rawLabelThreshold").let { normal ->
        if (diagnostic) config.optDouble("debugRawLabelThreshold", normal) else normal
    }
    val timeoutSeconds = config.getLong("timeoutSeconds")
    val grantSeconds = config.getLong("verificationGrantSeconds")
    val locationLimit = config.getDouble("maxLocationAccuracyMeters")
    private val centerWeight = config.getDouble("centerWeight")
    private val wholeWeight = config.getDouble("wholeWeight")
    // The standalone diagnostic runtime can evaluate a lower discovery cutoff.
    private val minimum = config.getDouble("minEssenceScore").let { normal ->
        if (diagnostic) config.optDouble("debugMinEssenceScore", normal) else normal
    }
    private val gap = config.getDouble("ambiguityGap")
    private val near = config.getJSONObject("nearDuplicate")
    val nearMillis = near.getLong("maxSeconds") * 1000
    private val maxMeters = near.getDouble("maxMeters")
    private val maxHamming = near.getInt("maxHammingDistance")
    private val outdoorConfig = config.getJSONObject("outdoor")
    private val outdoorLabels = ids(outdoorConfig.getJSONArray("support"))
    private val indoorLabels = ids(outdoorConfig.getJSONArray("indoor"))
    private val elements = Essence.values().associateWith {
        ids(config.getJSONObject("elementLabels").getJSONArray(it.name))
    }
    private val context = config.getJSONObject("contextLabels")
    private val contextMinimum = config.getDouble("contextMinScore")

    init {
        require(config.getInt("schemaVersion") == 1 && longEdge in 128..2048 && fraction in 0.1..1.0)
        require(abs(centerWeight + wholeWeight - 1.0) < 0.000001)
    }

    /** Use a max per category so correlated labels cannot inflate one element's score. */
    fun scores(full: List<ModelLabel>, center: List<ModelLabel>): List<Candidate> =
        elements.map { (kind, labels) ->
            Candidate(kind, centerWeight * maximum(center, labels) + wholeWeight * maximum(full, labels))
        }.sortedByDescending(Candidate::score)

    fun candidates(full: List<ModelLabel>, center: List<ModelLabel>): List<Candidate> {
        val ranked = scores(full, center)
        return ranked.filter { it.score >= minimum && ranked.first().score - it.score < gap }
    }

    fun outdoor(full: List<ModelLabel>): OutdoorEvidence {
        val outside = maximum(full, outdoorLabels)
        val inside = maximum(full, indoorLabels)
        val decision = when {
            outside >= outdoorConfig.getDouble("strongOutdoor") &&
                inside <= outdoorConfig.getDouble("maxIndoorForAccept") -> OutdoorDecision.ACCEPT
            inside >= outdoorConfig.getDouble("strongIndoor") &&
                outside < outdoorConfig.getDouble("maxOutdoorForReject") -> OutdoorDecision.REJECT
            else -> OutdoorDecision.UNCERTAIN
        }
        return OutdoorEvidence(decision, outside, inside)
    }

    fun contextTags(full: List<ModelLabel>, center: List<ModelLabel>): List<String> =
        context.keys().asSequence().filter { tag ->
            val labels = ids(context.getJSONArray(tag))
            max(maximum(full, labels), maximum(center, labels)) >= contextMinimum
        }.sorted().toList()

    fun duplicate(current: Fingerprint, previous: Fingerprint): DuplicateStatus {
        if (current.sha == previous.sha) return DuplicateStatus.EXACT
        if (current.essence != previous.essence || abs(current.capturedMillis - previous.capturedMillis) > nearMillis)
            return DuplicateStatus.UNIQUE
        val left = current.location?.takeIf { it.usable(locationLimit) } ?: return DuplicateStatus.UNIQUE
        val right = previous.location?.takeIf { it.usable(locationLimit) } ?: return DuplicateStatus.UNIQUE
        return if (left.distance(right) <= maxMeters && java.lang.Long.bitCount(current.difference xor previous.difference) <= maxHamming)
            DuplicateStatus.SUSPECTED else DuplicateStatus.UNIQUE
    }

    private fun ids(array: JSONArray): Set<Int> = (0 until array.length()).map(array::getInt).toSet()
    private fun maximum(labels: List<ModelLabel>, allowed: Set<Int>): Double =
        labels.asSequence().filter { it.index in allowed }.maxOfOrNull(ModelLabel::score) ?: 0.0
}
