package edu.dku.reworld.reality.exploration

import java.time.Instant
import kotlin.math.*

internal data class GridCell(val version: Int, val x: Int, val y: Int) {
    val id: String get() = "grid-v$version:$x:$y"
}
internal data class GridPoint(val cell: GridCell, val edgeMeters: Double)
internal data class GridFix(
    val latitude: Double, val longitude: Double, val accuracy: Float, val elapsed: Long, val utc: Instant
)
internal data class RegionVisit(val cell: GridCell, val utc: Instant)

/** WGS84 coordinates map to signed, globally stable Web Mercator cells. */
internal class ExplorationGrid(private val rules: ExplorationRules) {
    fun point(lat: Double, lon: Double): GridPoint? {
        if (lat !in -85.05112878..85.05112878 || lon !in -180.0..180.0) return null
        val phi = Math.toRadians(lat)
        val x = EARTH_RADIUS * Math.toRadians(if (lon == 180.0) -180.0 else lon)
        val y = if (lat == 0.0) 0.0 else EARTH_RADIUS * ln(tan(PI / 4 + phi / 2))
        val cx = floor(x / rules.size).toInt()
        val cy = floor(y / rules.size).toInt()
        val dx = x - cx * rules.size
        val dy = y - cy * rules.size
        val edge = min(min(dx, rules.size - dx), min(dy, rules.size - dy)) * cos(phi)
        return GridPoint(GridCell(rules.gridVersion, cx, cy), edge)
    }

    companion object { private const val EARTH_RADIUS = 6378137.0 }
}

/** Require fresh, ordered fixes, repeated observations, dwell, and distance from a cell border. */
internal class GridGate(private val rules: ExplorationRules) {
    private data class Candidate(val cell: GridCell, val start: Long, val count: Int)
    private val grid = ExplorationGrid(rules)
    private var candidate: Candidate? = null
    private var lastFix = Long.MIN_VALUE

    fun reset() { candidate = null; lastFix = Long.MIN_VALUE }

    fun good(fix: GridFix, now: Long): Boolean =
        fix.elapsed >= 0 && now - fix.elapsed in 0..rules.maxAgeMillis &&
            fix.accuracy > 0 && fix.accuracy <= rules.accuracy && grid.point(fix.latitude, fix.longitude) != null

    fun offer(fix: GridFix, now: Long, current: String?): RegionVisit? {
        if (fix.elapsed <= lastFix) return null
        val previous = lastFix
        lastFix = fix.elapsed
        if (!good(fix, now)) { candidate = null; return null }
        val point = grid.point(fix.latitude, fix.longitude) ?: return null
        if (point.cell.id == current || point.edgeMeters < rules.boundary) { candidate = null; return null }
        val next = candidate?.takeIf { it.cell == point.cell && fix.elapsed - previous <= rules.maxAgeMillis }
            ?.let { it.copy(count = it.count + 1) } ?: Candidate(point.cell, fix.elapsed, 1)
        candidate = next
        return if (next.count >= rules.consecutive && fix.elapsed - next.start >= rules.dwellMillis)
            RegionVisit(point.cell, fix.utc) else null
    }
}
