package edu.dku.reworld.reality

import edu.dku.reworld.reality.vision.CaptureLocation
import edu.dku.reworld.reality.vision.Fingerprint
import edu.dku.reworld.reality.vision.ModelLabel
import edu.dku.reworld.reality.vision.OutdoorDecision
import edu.dku.reworld.reality.vision.VisionRules
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test

class VisionRulesTest {
    private val config = JSONObject(requireNotNull(javaClass.getResourceAsStream("/vision.json"))
        .bufferedReader().use { it.readText() })
    private val rules = VisionRules(config)

    @Test fun focusPromotesOneLakeSubjectAndDoesNotAccumulateSynonyms() {
        val full = listOf(label(54, .92), label(266, .82), label(241, .70))
        val crop = listOf(label(241, .92), label(284, .80), label(54, .40))
        assertEquals(listOf(Essence.AQUA), rules.candidates(full, crop).map {it.essence})
        assertEquals(.854, rules.scores(full, crop).first().score, .0001)
    }

    @Test fun ambiguousCandidatesAreBothEligibleAndWeakCategoriesAreExcluded() {
        val full = listOf(label(337, .80), label(54, .82), label(266, .57))
        val crop = listOf(label(337, .82), label(54, .85), label(266, .59))
        val options = rules.candidates(full, crop)
        assertEquals(listOf(Essence.SKY, Essence.TERRA), options.map { it.essence })
        assertTrue(rules.candidates(listOf(label(999, .99)), emptyList()).isEmpty())
        assertTrue(rules.candidates(listOf(label(54, .99)), emptyList()).isEmpty())
    }

    @Test fun diagnosticCutoffAdmitsSecondCandidateWithoutWideningAmbiguityGap() {
        val diagnostic = VisionRules(config, diagnostic = true)
        val weak = listOf(label(54, .31), label(337, .21), label(266, .19))
        assertTrue(rules.candidates(weak, weak).isEmpty())
        assertEquals(listOf(Essence.SKY, Essence.TERRA), diagnostic.candidates(weak, weak).map { it.essence })
        val wide = listOf(label(54, .75), label(337, .21))
        assertEquals(listOf(Essence.SKY), diagnostic.candidates(wide, wide).map { it.essence })
        val scores = diagnostic.scores(wide, wide).associate { it.essence to it.score }
        assertEquals(6, scores.size)
        assertEquals(.21, scores.getValue(Essence.TERRA), .0001)
        assertEquals(.10, diagnostic.rawThreshold, .0001)
        assertEquals(.35, rules.rawThreshold, .0001)
    }

    @Test fun indoorAndOutdoorConflictIsUncertainAndNoSeasonIsInferredFromDate() {
        assertEquals(OutdoorDecision.ACCEPT, rules.outdoor(listOf(label(193, .88))).decision)
        assertEquals(OutdoorDecision.REJECT, rules.outdoor(listOf(label(289, .83))).decision)
        assertEquals(OutdoorDecision.UNCERTAIN, rules.outdoor(listOf(label(54, .89), label(289, .76))).decision)
        assertTrue(rules.contextTags(listOf(label(54, .99)), emptyList()).isEmpty())
        assertEquals(listOf("FESTIVE_DECORATION"), rules.contextTags(listOf(label(81, .82)), emptyList()))
    }

    @Test fun duplicateRequiresHashOrAllFourNearConditions() {
        val photo = Fingerprint("a", 0L, 1_000_000L, Essence.FLORA, CaptureLocation(31.0, 120.0, 12f))
        assertEquals(DuplicateStatus.EXACT, rules.duplicate(photo, photo.copy(capturedMillis = 1_000_000_000)))
        val near = photo.copy(sha = "b", difference = 31L, capturedMillis = 1_300_000L,
            location = CaptureLocation(31.0001, 120.0, 12f))
        assertEquals(DuplicateStatus.SUSPECTED, rules.duplicate(photo, near))
        assertEquals(DuplicateStatus.UNIQUE, rules.duplicate(photo, near.copy(capturedMillis = 1_300_001L)))
        assertEquals(DuplicateStatus.UNIQUE, rules.duplicate(photo, near.copy(essence = Essence.TERRA)))
        assertEquals(DuplicateStatus.UNIQUE, rules.duplicate(photo, near.copy(difference = 63)))
        assertEquals(DuplicateStatus.UNIQUE, rules.duplicate(photo, near.copy(location = null)))
        assertEquals(DuplicateStatus.UNIQUE, rules.duplicate(photo, near.copy(location = CaptureLocation(31.01, 120.0, 12f))))
        assertEquals(DuplicateStatus.UNIQUE, rules.duplicate(photo, near.copy(location = CaptureLocation(31.0, 120.0, 35f))))
    }

    private fun label(id: Int, score: Double) = ModelLabel(id, "fixture-$id", score)
}
