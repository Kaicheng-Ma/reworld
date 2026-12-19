package edu.dku.reworld.reality

import edu.dku.reworld.reality.exploration.ActiveClock
import edu.dku.reworld.reality.exploration.ClockPoint
import edu.dku.reworld.reality.exploration.ExplorationGrid
import edu.dku.reworld.reality.exploration.ExplorationRules
import edu.dku.reworld.reality.exploration.GridFix
import edu.dku.reworld.reality.exploration.GridGate
import edu.dku.reworld.reality.exploration.SessionRecord
import edu.dku.reworld.reality.exploration.SessionState
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test
import java.time.Instant
import java.time.LocalDate
import java.time.ZoneId

class ExplorationRulesTest {
    private val rules = ExplorationRules.from(JSONObject(requireNotNull(javaClass.getResourceAsStream("/exploration.json"))
        .bufferedReader().use { it.readText() }))
    private val original = SessionRecord("10000000-0000-4000-8000-000000000101",
        "10000000-0000-4000-8000-000000000102", "MODEL_SUPPORTED",
        Instant.parse("2026-12-12T15:59:57.123456789Z"), ZoneId.of("Asia/Shanghai"), SessionState.ACTIVE, 1)

    @Test fun splitsMonotonicTimeAtLocalMidnightAndUsesCumulativeEvents() {
        val earlier = LocalDate.parse("2026-12-12")
        val later = earlier.plusDays(1)
        val withTime = original.copy(millisByDay = mapOf(earlier to 8_000))
        val start = ClockPoint(1_000, withTime.started)
        val first = ActiveClock.advance(withTime, start, 6_000, rules.trustedGapMillis)
        assertEquals(10_877L, first.totals[earlier])
        assertEquals(2_123L, first.totals[later])
        val revised = withTime.copy(revision = 2, millisByDay = first.totals)
        val checkpoints = ActiveClock.checkpoints(withTime, revised, first.completedDays)
        assertEquals(listOf(earlier, later), checkpoints.map { it.gameDate })
        assertEquals(listOf(10, 2), checkpoints.map { it.payload.getInt("activeSeconds") })
        val second = ActiveClock.advance(revised, first.end, 8_000, rules.trustedGapMillis)
        assertEquals(4_123L, second.totals[later])
        assertEquals(10_877L, second.totals[earlier])
    }

    @Test fun gapsAndRecoveryNeverCreditUnknownTime() {
        val active = original.copy(millisByDay = mapOf(LocalDate.parse("2026-12-12") to 30_000))
        val point = ClockPoint(10_000, active.started)
        assertNull(ActiveClock.advance(active, point, 9_999, rules.trustedGapMillis).end)
        assertNull(ActiveClock.advance(active, point, 130_001, rules.trustedGapMillis).end)
        val paused = ActiveClock.recover(active)
        assertEquals(SessionState.PAUSED, paused.state)
        assertEquals("PROCESS_INTERRUPTED", paused.reason)
        assertEquals(30, paused.seconds().toInt())
        assertEquals(paused, ActiveClock.recover(paused))
        assertEquals(paused, SessionRecord.parse(paused.json().toString()))
    }

    @Test fun stableSignedGridAndDateLine() {
        val grid = ExplorationGrid(rules)
        assertEquals("grid-v1:0:0", grid.point(.00045, .00045)!!.cell.id)
        assertEquals("grid-v1:-1:-1", grid.point(-.00045, -.00045)!!.cell.id)
        assertEquals(grid.point(30.0, -180.0)!!.cell, grid.point(30.0, 180.0)!!.cell)
        assertNull(grid.point(90.0, 0.0))
        assertNull(grid.point(Double.NaN, 0.0))
    }

    @Test fun noisyBorderOldFixesAndPoorAccuracyCannotTriggerFirstVisit() {
        val gate = GridGate(rules)
        fun at(ms: Long, lon: Double = .00045, accuracy: Float = 15f) =
            GridFix(.00045, lon, accuracy, ms, original.started.plusMillis(ms))
        assertNull(gate.offer(at(1000), 1000, null))
        assertNull(gate.offer(at(2000, .000899), 2000, null)) // Near the cell border.
        assertNull(gate.offer(at(3000), 3000, null))
        assertNull(gate.offer(at(5000, accuracy = 31f), 5000, null))
        assertNull(gate.offer(at(6000), 25000, null)) // Stale fix.
        assertNull(gate.offer(at(25000), 25000, null))
        assertNull(gate.offer(at(25000), 26000, null)) // Duplicate sample timestamp.
        val first = gate.offer(at(30000), 30000, null)
        assertEquals("grid-v1:0:0", first?.cell?.id)
        assertNull(gate.offer(at(35000), 35000, first!!.cell.id))
        assertNull(gate.offer(at(40000, .00135), 40000, first.cell.id))
        val second = gate.offer(at(45000, .00135), 45000, first.cell.id)
        assertEquals("grid-v1:1:0", second?.cell?.id)
    }
}
