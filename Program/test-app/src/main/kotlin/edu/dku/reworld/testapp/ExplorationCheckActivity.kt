package edu.dku.reworld.testapp

import android.app.Activity
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.util.Log
import android.widget.Button
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import edu.dku.reworld.reality.NativeBridge
import org.json.JSONArray
import org.json.JSONObject

/** Real-location host for WP04. The APK has its own Android sandbox and uses real verification grants. */
class ExplorationCheckActivity : Activity() {
    private lateinit var info: TextView
    private lateinit var feedback: TextView
    private val ui = Handler(Looper.getMainLooper())
    private var captureId: String? = null
    private var verifiedId: String? = null
    private var sessionId: String? = null
    private var verificationNote = ""
    private var visibleState = ""
    private var pending: Pair<String, JSONObject>? = null
    private var retries = 0

    private val refresh = object : Runnable {
        override fun run() {
            updateView()
            ui.postDelayed(this, 500)
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        NativeBridge.request("initialize", """{"schemaVersion":1,"mode":"NORMAL"}""")
        captureId = savedInstanceState?.getString("captureId")
        verifiedId = savedInstanceState?.getString("verifiedId")
        val panel = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; setPadding(20, 20, 20, 20) }
        panel.addView(TextView(this).apply { text = "WP04 · Outdoor session test"; textSize = 22f })
        info = TextView(this).apply { textSize = 16f }
        feedback = TextView(this).apply { textSize = 15f }
        panel.addView(info)
        button(panel, "Allow precise location") {
            val response = call("requestPermissions", JSONObject().put("permissions", JSONArray().put("LOCATION")))
            feedback.text = if (response.optJSONObject("data")?.optBoolean("preciseLocationGranted") == true)
                "Precise location granted." else response.optString("message")
        }
        button(panel, "Verify outdoor scene") {
            val response = call("beginVerificationCapture")
            val new = response.optJSONObject("data")?.optString("captureId")
            if (!new.isNullOrBlank()) {
                captureId = new
                verifiedId = null
                verificationNote = "Taking outdoor photo."
            } else feedback.text = response.optString("message")
        }
        button(panel, "Start verified session") {
            val grant = verifiedId
            if (grant != null) submit("startSession", JSONObject().put("verificationId", grant))
            else feedback.text = "Complete the outdoor verification first."
        }
        button(panel, "Pause") { sendSession("pauseSession") }
        button(panel, "Resume") { sendSession("resumeSession") }
        button(panel, "Stop") { sendSession("endSession") }
        button(panel, "Read explored cells") { submit("getVisitedRegions", JSONObject()) }
        panel.addView(feedback)
        setContentView(ScrollView(this).apply { addView(panel) })
    }

    override fun onResume() { super.onResume(); ui.post(refresh) }
    override fun onPause() { ui.removeCallbacks(refresh); super.onPause() }

    override fun onSaveInstanceState(out: Bundle) {
        out.putString("captureId", captureId)
        out.putString("verifiedId", verifiedId)
        super.onSaveInstanceState(out)
    }

    private fun updateView() {
        val snapshot = call("getSessionSnapshot").optJSONObject("data")?.optJSONObject("snapshot")
        val state = snapshot?.optString("state") ?: "LOADING"
        sessionId = snapshot?.takeUnless { it.isNull("sessionId") }?.optString("sessionId")
        if (state != visibleState) {
            Log.i("ReWorldWP04Test", "ui state=$state seconds=${snapshot?.optLong("activeSeconds") ?: 0}")
            visibleState = state
        }
        captureId?.let { key ->
            val data = call("getCaptureStatus", JSONObject().put("captureId", key)).optJSONObject("data")
            if (data != null) {
                val result = data.optJSONObject("result")
                val phase = data.optString("state")
                verificationNote = "Verification: $phase " + (result?.optString("verificationStatus") ?: "")
                if (phase == "VERIFIED") verifiedId = result?.optString("verificationId")
            }
        }
        info.text = "$verificationNote\n$state · ${snapshot?.optLong("activeSeconds") ?: 0}s" +
            "\nGPS: ${snapshot?.optString("locationQuality") ?: "UNAVAILABLE"} · " +
            "new cells: ${snapshot?.optInt("newRegionsThisSession") ?: 0}" +
            if (snapshot != null && !snapshot.isNull("reason")) "\n${snapshot.optString("reason")}" else ""

        pending?.let { (operation, args) ->
            val reply = call(operation, args)
            val code = reply.optString("code")
            if (code != "BUSY" || --retries <= 0) {
                pending = null
                val regions = reply.optJSONObject("data")?.optJSONObject("snapshot")
                feedback.text = if (regions != null)
                    "Explored cells: ${regions.optLong("totalVisited")} · New this session: ${regions.optInt("newRegionsThisSession")}"
                else "$code ${reply.optString("message")}"
                if (operation == "startSession" && code == "OK") {
                    verifiedId = null
                    captureId = null
                }
                Log.i("ReWorldWP04Test", "operation=$operation code=$code totalVisited=${regions?.optLong("totalVisited") ?: "-"}")
            }
        }
    }

    private fun call(op: String, args: JSONObject = JSONObject()) = JSONObject(NativeBridge.request(op, args.toString()))

    private fun sendSession(op: String) {
        val uid = sessionId
        if (uid == null) feedback.text = "No current session." else submit(op, JSONObject().put("sessionId", uid))
    }

    private fun submit(op: String, args: JSONObject) {
        if (pending != null) { feedback.text = "Wait for the current command."; return }
        pending = op to args
        retries = 30
        updateView()
    }

    private fun button(panel: LinearLayout, label: String, action: () -> Unit) {
        panel.addView(Button(this).apply { text = label; setOnClickListener { action() } })
    }
}
