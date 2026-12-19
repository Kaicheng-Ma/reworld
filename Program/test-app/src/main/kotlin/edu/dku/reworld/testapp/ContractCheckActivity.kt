package edu.dku.reworld.testapp

import android.app.Activity
import android.content.Intent
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.util.Log
import android.widget.Button
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import edu.dku.reworld.reality.NativeBridge
import edu.dku.reworld.reality.exploration.ExplorationDiagnostics
import edu.dku.reworld.reality.vision.VisionCoordinator
import org.json.JSONObject

/** Queries the normal bridge and offers an explicit SQLite check in isolated diagnostic stores. */
class ContractCheckActivity : Activity() {
    private lateinit var output: TextView
    private lateinit var checkButton: Button
    private val vision by lazy { VisionCoordinator.diagnostic(this) }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val initialize = NativeBridge.request("initialize", """{"schemaVersion":1,"mode":"NORMAL"}""")
        output = TextView(this).apply { textSize = 16f }
        checkButton = Button(this).apply {
            text = "Run WP02 checks"
            setOnClickListener { runChecks() }
        }
        val panel = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(24, 24, 24, 24)
            addView(checkButton)
            addView(Button(this@ContractCheckActivity).apply {
                text = "Read native diagnostics"
                setOnClickListener { showBridge(initialize) }
            })
            addView(Button(this@ContractCheckActivity).apply {
                text = "Outdoor verification (DEBUG)"
                setOnClickListener {
                    val reply = vision.beginVerificationCapture()
                    output.text = "${reply.code} ${reply.message}"
                }
            })
            addView(Button(this@ContractCheckActivity).apply {
                text = "Take discovery photo (DEBUG)"
                setOnClickListener {
                    val reply = vision.captureDiscovery()
                    output.text = "${reply.code} ${reply.message}"
                }
            })
            addView(Button(this@ContractCheckActivity).apply {
                text = "Read DEBUG journal"
                setOnClickListener { pollJournal() }
            })
            addView(Button(this@ContractCheckActivity).apply {
                text = "Outdoor session (WP04)"
                setOnClickListener { startActivity(Intent(this@ContractCheckActivity, ExplorationCheckActivity::class.java)) }
            })
            addView(output)
        }
        setContentView(ScrollView(this).apply { addView(panel) })
        showBridge(initialize)
        if (intent.getBooleanExtra("wp02_self_test", false)) runChecks()
        if (intent.getBooleanExtra("wp04_self_test", false)) {
            val context = applicationContext
            Thread({
                val message = try { ExplorationDiagnostics.run(context) } catch (error: Exception) {
                    Log.e("ReWorldWP04Test", "SELF_TEST FAIL", error)
                    "WP04: FAIL (${error.message})"
                }
                runOnUiThread { if (!isDestroyed) output.text = message }
            }, "ReWorld-WP04-Check").start()
        }
        if (intent.getBooleanExtra("wp04_open_session", false))
            startActivity(Intent(this, ExplorationCheckActivity::class.java))
    }

    private fun pollJournal() {
        val handler = Handler(Looper.getMainLooper())
        val args = JSONObject().put("limit", 8)
        var remaining = 20
        val poll = object : Runnable {
            override fun run() {
                if (isDestroyed) return
                val reply = vision.journal(args)
                if (reply.code == "BUSY" && --remaining > 0) handler.postDelayed(this, 150)
                else {
                    val records = reply.data?.optJSONArray("records")
                    val latest = records?.optJSONObject(0)
                    output.text = "DEBUG journal · ${reply.code}\nRecords: ${records?.length() ?: 0}" +
                        (if (latest == null) "" else "\nLatest: ${latest.optString("primaryEssence")} · ${latest.optString("duplicateStatus")}")
                    if (latest != null) Log.i("ReWorldWP03",
                        "DEBUG journal records=${records.length()} latest=${latest.optString("primaryEssence")} duplicate=${latest.optString("duplicateStatus")}")
                }
            }
        }
        poll.run()
    }
    private fun showBridge(initialize: String) {
        val diagnostics = NativeBridge.request("getDiagnostics", "{}")
        output.text = "Re:World Contract Check\n\n$initialize\n\n${JSONObject(diagnostics).toString(2)}"
    }

    private fun runChecks() {
        checkButton.isEnabled = false
        output.text = "Running WP02 SQLite checks…"
        val context = applicationContext
        Thread({
            val message = try {
                Wp02DeviceCheck.run(context)
            } catch (error: Exception) {
                Log.e("ReWorldWP02", "SELF_TEST FAIL", error)
                "WP02: FAIL (${error.javaClass.simpleName}: ${error.message})"
            }
            runOnUiThread {
                if (!isDestroyed) {
                    output.text = message
                    checkButton.isEnabled = true
                }
            }
        }, "ReWorld-WP02-Check").start()
    }
}
