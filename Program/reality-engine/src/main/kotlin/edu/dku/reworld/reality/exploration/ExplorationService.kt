package edu.dku.reworld.reality.exploration

import android.Manifest
import android.app.Activity
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Intent
import android.content.pm.PackageManager
import android.content.pm.ServiceInfo
import android.location.Location
import android.location.LocationListener
import android.location.LocationManager
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.os.PowerManager
import android.util.Log
import android.widget.Toast
import edu.dku.reworld.reality.NativeBridge
import java.time.Instant
import java.util.concurrent.TimeUnit

/** Location foreground service forwards callbacks to the Activity Worker, including across lock screen. */
class ExplorationService : Service() {
    private val main = Handler(Looper.getMainLooper())
    private val location by lazy { getSystemService(LocationManager::class.java) }
    private val notifications by lazy { getSystemService(NotificationManager::class.java) }
    private val power by lazy { getSystemService(PowerManager::class.java) }
    private var id: String? = null
    private var listening = false
    private var registeredReady = false
    private var launchFailed = false
    private var lastNotification = ""
    private var finished = false

    private val listener = object : LocationListener {
        override fun onLocationChanged(value: Location) {
            val session = id ?: return
            if (!value.hasAccuracy() || value.time <= 0) return
            // Only system GPS fixes may reach the real session; fixtures use the isolated DEBUG ledger.
            @Suppress("DEPRECATION")
            if (value.isFromMockProvider) return
            NativeBridge.sessionOrNull()?.offerFix(session, GridFix(value.latitude, value.longitude, value.accuracy,
                TimeUnit.NANOSECONDS.toMillis(value.elapsedRealtimeNanos), Instant.ofEpochMilli(value.time)))
        }
        override fun onProviderEnabled(provider: String) = Unit
        override fun onProviderDisabled(provider: String) { interrupt("GPS_DISABLED") }
        @Deprecated("Retained for the Android 10 LocationListener contract.")
        override fun onStatusChanged(provider: String?, status: Int, extras: Bundle?) = Unit
    }

    private val beat = object : Runnable {
        override fun run() {
            if (finished) return
            val session = id ?: return
            val coordinator = NativeBridge.sessionOrNull() ?: run { stopSelf(); return }
            val state = coordinator.snapshot()
            if (state.optString("sessionId") != session || state.optString("state") in setOf("ENDED", "FAILED")) {
                stopSelf()
                return
            }
            val active = state.optString("state") == "ACTIVE"
            if (active) {
                if (!registeredReady) registeredReady = coordinator.serviceReady(session)
                if (!listening) startListening(coordinator.sampleMillis())
                coordinator.tick(session, power.isInteractive)
            } else {
                registeredReady = false
                stopListening()
            }
            val title = if (active) "Exploration active" else "Exploration paused"
            val text = "${state.optLong("activeSeconds")} s · ${state.optString("locationQuality")}"
            if (lastNotification != "$title|$text") {
                lastNotification = "$title|$text"
                notifications.notify(NOTIFICATION, notice(title, text, session, active))
            }
            main.postDelayed(this, coordinator.sampleMillis())
        }
    }

    override fun onBind(intent: Intent?) = null

    override fun onCreate() {
        super.onCreate()
        notifications.createNotificationChannel(NotificationChannel(CHANNEL, "Re:World exploration",
            NotificationManager.IMPORTANCE_LOW))
        try {
            startForeground(NOTIFICATION, notice("Preparing exploration", "Starting location service", null, true),
                ServiceInfo.FOREGROUND_SERVICE_TYPE_LOCATION)
        } catch (error: RuntimeException) {
            launchFailed = true
            Log.w(TAG, "Foreground startup failed: ${error.javaClass.simpleName}")
        }
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        val requested = intent?.getStringExtra("sessionId")
        if (requested == null) { stopSelf(); return START_NOT_STICKY }
        if (id != null && id != requested && intent.action != null) return START_NOT_STICKY
        id = requested
        if (launchFailed) {
            interrupt("FOREGROUND_PERMISSION_DENIED")
            stopSelf()
            return START_NOT_STICKY
        }
        val coordinator = NativeBridge.sessionOrNull()
        if (coordinator == null) { stopSelf(); return START_NOT_STICKY }
        val action = intent.action
        if (action in setOf("PAUSE", "RESUME", "STOP")) {
            retry { coordinator.notificationCommand(requested, requireNotNull(action)) }
        } else {
            registeredReady = false
        }
        main.removeCallbacks(beat)
        main.post(beat)
        return START_NOT_STICKY
    }

    private fun startListening(interval: Long) {
        try {
            location.requestLocationUpdates(LocationManager.GPS_PROVIDER, interval, 0f, listener, Looper.getMainLooper())
            listening = true
        } catch (_: SecurityException) {
            interrupt("LOCATION_PERMISSION_LOST")
        } catch (_: IllegalArgumentException) {
            interrupt("GPS_UNAVAILABLE")
        }
    }

    private fun stopListening() {
        if (!listening) return
        try { location.removeUpdates(listener) } catch (_: SecurityException) { }
        listening = false
    }

    private fun interrupt(reason: String) {
        val session = id ?: return
        val coordinator = NativeBridge.sessionOrNull() ?: return
        retry { coordinator.serviceInterrupted(session, reason) }
    }

    private fun notice(title: String, text: String, session: String?, active: Boolean): Notification {
        val result = Notification.Builder(this, CHANNEL)
            .setSmallIcon(android.R.drawable.ic_menu_mylocation)
            .setOngoing(true).setContentTitle(title).setContentText(text)
        packageManager.getLaunchIntentForPackage(packageName)?.let {
            result.setContentIntent(PendingIntent.getActivity(this, 10, it, PendingIntent.FLAG_IMMUTABLE))
        }
        if (session != null) {
            val command = if (active) "PAUSE" else "RESUME"
            result.addAction(Notification.Action.Builder(null, if (active) "Pause" else "Resume",
                commandIntent(command, session, 11)).build())
            result.addAction(Notification.Action.Builder(null, "Stop", commandIntent("STOP", session, 12)).build())
        }
        return result.build()
    }

    private fun commandIntent(action: String, session: String, requestCode: Int): PendingIntent =
        PendingIntent.getService(this, requestCode, Intent(this, ExplorationService::class.java)
            .setAction(action).putExtra("sessionId", session), PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE)

    override fun onDestroy() {
        finished = true
        main.removeCallbacks(beat)
        stopListening()
        interrupt("SERVICE_INTERRUPTED")
        stopForeground(STOP_FOREGROUND_REMOVE)
        super.onDestroy()
    }

    // A saturated Activity FIFO cannot silently discard a service stop/pause signal.
    private fun retry(remaining: Int = 40, submit: () -> Boolean) {
        if (!submit() && remaining > 0) main.postDelayed({ retry(remaining - 1, submit) }, 250)
    }

    companion object {
        private const val TAG = "ReWorldWP04"
        private const val CHANNEL = "reworld-exploration"
        private const val NOTIFICATION = 306
    }
}

/** Request while-in-use location from a visible, app-private activity. */
class LocationPermissionActivity : Activity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        if (savedInstanceState == null)
            requestPermissions(arrayOf(Manifest.permission.ACCESS_FINE_LOCATION, Manifest.permission.ACCESS_COARSE_LOCATION), 306)
    }

    override fun onRequestPermissionsResult(code: Int, permissions: Array<String>, results: IntArray) {
        super.onRequestPermissionsResult(code, permissions, results)
        if (code == 306) {
            if (checkSelfPermission(Manifest.permission.ACCESS_FINE_LOCATION) != PackageManager.PERMISSION_GRANTED) {
                Toast.makeText(this, "Precise location permission is needed to start exploration.", Toast.LENGTH_LONG).show()
            } else if (Build.VERSION.SDK_INT >= 33 &&
                checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) {
                requestPermissions(arrayOf(Manifest.permission.POST_NOTIFICATIONS), 307)
                return
            }
        }
        finish()
    }
}
