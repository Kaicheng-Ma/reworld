package edu.dku.reworld.reality.vision

import android.Manifest
import android.content.pm.PackageManager
import android.content.res.ColorStateList
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.graphics.drawable.RippleDrawable
import android.hardware.camera2.CameraAccessException
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.view.View
import android.widget.Button
import android.widget.FrameLayout
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import androidx.activity.ComponentActivity
import androidx.activity.OnBackPressedCallback
import androidx.activity.result.contract.ActivityResultContracts
import androidx.camera.core.CameraSelector
import androidx.camera.core.CameraState
import androidx.camera.core.ImageCapture
import androidx.camera.core.ImageCaptureException
import androidx.camera.core.Preview
import androidx.camera.core.UseCaseGroup
import androidx.camera.lifecycle.ProcessCameraProvider
import androidx.camera.view.PreviewView
import androidx.core.content.ContextCompat
import org.json.JSONObject

/** Native CameraX screen. Only the rear-camera JPEG from this screen enters the vision pipeline. */
class VisionCameraActivity : ComponentActivity() {
    private lateinit var coordinator: VisionCoordinator
    private lateinit var captureId: String
    private lateinit var preview: PreviewView
    private lateinit var previewFrame: FrameLayout
    private lateinit var status: TextView
    private lateinit var results: ScrollView
    private lateinit var shutter: Button
    private lateinit var actions: LinearLayout
    private var provider: ProcessCameraProvider? = null
    private var capture: ImageCapture? = null
    private var lastScreen = ""
    private var returned = false
    private var cameraRequested = false
    private var cameraStartPending = false
    private var streaming = false
    private val previewTimeout = Runnable { finishCameraFailure("CAMERA_TIMEOUT") }
    private val main = Handler(Looper.getMainLooper())

    private val permission = registerForActivityResult(ActivityResultContracts.RequestPermission()) { allowed ->
        if (allowed) requestCamera() else coordinator.fail(captureId, "PERMISSION_DENIED")
    }
    private val redraw = object : Runnable {
        override fun run() {
            render()
            main.postDelayed(this, 160)
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        captureId = intent.getStringExtra("captureId").orEmpty()
        coordinator = VisionCoordinator.windows[captureId] ?: run { finish(); return }
        val verify = coordinator.isVerification(captureId)
        // The camera keeps its native capture flow and uses the same warm surface and green accents as Unity.
        val root = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setBackgroundColor(PAPER)
            setPadding(dp(18), dp(20), dp(18), dp(12))
        }
        root.addView(TextView(this).apply {
            text = (if (coordinator.diagnosticMode()) "DEBUG · " else "") +
                (if (verify) "Outdoor verification" else "Photo discovery")
            textSize = 26f
            setTextColor(INK)
            typeface = Typeface.create("sans-serif-medium", Typeface.NORMAL)
        })
        status = TextView(this).apply {
            textSize = 15f
            setTextColor(MUTED)
            setPadding(dp(12), dp(10), dp(12), dp(10))
            background = rounded(SOFT)
        }
        root.addView(status, LinearLayout.LayoutParams(-1, -2).apply {
            topMargin = dp(12)
            bottomMargin = dp(10)
        })
        preview = PreviewView(this).apply {
            implementationMode = PreviewView.ImplementationMode.COMPATIBLE
            scaleType = PreviewView.ScaleType.FILL_CENTER
        }
        previewFrame = FrameLayout(this).apply {
            background = rounded(INK)
            clipToOutline = true
            addView(preview, FrameLayout.LayoutParams(-1, -1))
            if (!verify) addView(Guide(this@VisionCameraActivity, coordinator.frameFraction),
                FrameLayout.LayoutParams(-1, -1))
        }
        root.addView(previewFrame, LinearLayout.LayoutParams(-1, 0, 1f))
        shutter = actionButton("Take photo", true, ::shoot).apply { isEnabled = false }
        root.addView(shutter)
        actions = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        // Result scores and candidate buttons can scroll while Return remains reachable.
        results = ScrollView(this).apply {
            visibility = View.GONE
            addView(actions, FrameLayout.LayoutParams(-1, -2))
        }
        root.addView(results, LinearLayout.LayoutParams(-1, 0, 1f))
        root.addView(actionButton("Return", false, ::returnToHost))
        setContentView(root)
        preview.addOnLayoutChangeListener { _, _, _, _, _, _, _, _, _ -> startCameraIfReady() }
        onBackPressedDispatcher.addCallback(this, object : OnBackPressedCallback(true) {
            override fun handleOnBackPressed() = returnToHost()
        })
        main.post(redraw)
        if (ContextCompat.checkSelfPermission(this, Manifest.permission.CAMERA) == PackageManager.PERMISSION_GRANTED)
            requestCamera()
        else permission.launch(Manifest.permission.CAMERA)
    }

    override fun onPostResume() {
        super.onPostResume()
        startCameraIfReady()
        if (cameraRequested && cameraStartPending) {
            if (!streaming) armPreviewTimeout()
            else shutter.isEnabled = coordinator.status(captureId).data?.optString("state") == "OPENING"
        }
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (hasFocus) startCameraIfReady()
    }

    override fun onPause() {
        main.removeCallbacks(previewTimeout)
        shutter.isEnabled = false
        super.onPause()
    }

    private fun requestCamera() {
        cameraRequested = true
        startCameraIfReady()
    }

    private fun startCameraIfReady() {
        // A resumed, focused, measured Activity is required before querying the rear camera.
        if (!cameraRequested || cameraStartPending || isFinishing || isDestroyed ||
            !::preview.isInitialized || !hasWindowFocus() ||
            !lifecycle.currentState.isAtLeast(androidx.lifecycle.Lifecycle.State.RESUMED)) return
        val viewport = preview.viewPort ?: return
        cameraStartPending = true
        armPreviewTimeout()
        val executor = ContextCompat.getMainExecutor(this)
        val pending = ProcessCameraProvider.getInstance(this)
        pending.addListener({
            if (!cameraRequested || isFinishing || isDestroyed) return@addListener
            if (!hasWindowFocus() || !lifecycle.currentState.isAtLeast(androidx.lifecycle.Lifecycle.State.RESUMED)) {
                cameraStartPending = false
                main.removeCallbacks(previewTimeout)
                return@addListener
            }
            try {
                val owner = pending.get()
                val usePreview = Preview.Builder().build().also { it.setSurfaceProvider(preview.surfaceProvider) }
                val useCapture = ImageCapture.Builder()
                    .setCaptureMode(ImageCapture.CAPTURE_MODE_MINIMIZE_LATENCY)
                    .setTargetRotation(viewport.rotation).build()
                val group = UseCaseGroup.Builder().setViewPort(viewport)
                    .addUseCase(usePreview).addUseCase(useCapture).build()
                val camera = owner.bindToLifecycle(this, CameraSelector.DEFAULT_BACK_CAMERA, group)
                provider = owner
                capture = useCapture
                camera.cameraInfo.cameraState.observe(this) { state ->
                    val error = state.error ?: return@observe
                    val platformError = error.cause
                    if (platformError is CameraAccessException && platformError.reason == CameraAccessException.CAMERA_DISABLED ||
                        error.code == CameraState.ERROR_CAMERA_DISABLED) {
                        finishCameraFailure("CAMERA_DISABLED")
                    } else if (error.code == CameraState.ERROR_STREAM_CONFIG ||
                        error.code == CameraState.ERROR_CAMERA_FATAL_ERROR ||
                        error.code == CameraState.ERROR_DO_NOT_DISTURB_MODE_ENABLED) {
                        finishCameraFailure("CAMERA_ERROR")
                    }
                }
                preview.previewStreamState.observe(this) { state ->
                    streaming = state == PreviewView.StreamState.STREAMING
                    if (streaming) {
                        main.removeCallbacks(previewTimeout)
                        android.util.Log.i("ReWorldWP03", "Camera preview streaming")
                    } else if (lifecycle.currentState.isAtLeast(androidx.lifecycle.Lifecycle.State.RESUMED)) {
                        armPreviewTimeout()
                    }
                    shutter.isEnabled = streaming && coordinator.status(captureId).data?.optString("state") == "OPENING"
                }
            } catch (error: Exception) {
                android.util.Log.w("ReWorldWP03", "Camera setup failed: ${error.javaClass.simpleName}", error)
                finishCameraFailure("CAMERA_ERROR")
            }
        }, executor)
    }

    private fun armPreviewTimeout() {
        main.removeCallbacks(previewTimeout)
        main.postDelayed(previewTimeout, 8_000)
    }

    private fun finishCameraFailure(reason: String) {
        if (coordinator.status(captureId).data?.optString("state") != "OPENING") return
        android.util.Log.w("ReWorldWP03", "Camera preview failed: $reason")
        cameraRequested = false
        shutter.isEnabled = false
        main.removeCallbacks(previewTimeout)
        coordinator.fail(captureId, reason)
        provider?.unbindAll()
        render()
    }

    private fun shoot() {
        val camera = capture ?: return
        if (!coordinator.expose(captureId)) return
        shutter.isEnabled = false
        val file = coordinator.temporary(captureId)
        if (file.parentFile?.let { it.isDirectory || it.mkdirs() } != true) {
            coordinator.fail(captureId, "CAMERA_ERROR")
            return
        }
        camera.takePicture(ImageCapture.OutputFileOptions.Builder(file).build(), ContextCompat.getMainExecutor(this),
            object : ImageCapture.OnImageSavedCallback {
                override fun onImageSaved(output: ImageCapture.OutputFileResults) {
                    provider?.unbindAll()
                    coordinator.acceptPhoto(captureId)
                }
                override fun onError(exception: ImageCaptureException) {
                    file.delete()
                    coordinator.fail(captureId, "CAMERA_ERROR")
                }
            })
    }

    private fun render() {
        val data = coordinator.status(captureId).data ?: return
        val state = data.optString("state")
        if (lastScreen == state) return
        lastScreen = state
        actions.removeAllViews()
        val cameraVisible = state in setOf("OPENING", "CAPTURING")
        previewFrame.visibility = if (cameraVisible) View.VISIBLE else View.GONE
        shutter.visibility = if (cameraVisible) View.VISIBLE else View.GONE
        results.visibility = if (cameraVisible) View.GONE else View.VISIBLE
        val candidates = data.optJSONArray("candidates")
        val result = data.optJSONObject("result")
        val verify = coordinator.isVerification(captureId)
        val evidence = data.optJSONObject("outdoorEvidence")
        val scores = if (evidence == null) "" else
            "\nOutdoor evidence: %.2f · Indoor evidence: %.2f".format(evidence.optDouble("outdoorScore"), evidence.optDouble("indoorScore"))
        status.text = when (state) {
            "OPENING" -> if (verify) "Include the wider surroundings in your photo." else "Place your discovery inside the frame."
            "CAPTURING" -> "Taking photo…"
            "ANALYZING" -> "Analyzing on this device…"
            "MATCH" -> "One element matched."
            "PENDING_CONFIRMATION" -> "Several elements matched. Choose the main one."
            "SAVING" -> "Saving to the journal…"
            "CONFIRMED" -> "Saved: ${result?.optString("primaryEssence")} · ${result?.optString("duplicateStatus")}"
            "VERIFIED" -> "Outdoor verification accepted · ${result?.optString("verificationStatus")}$scores"
            "REJECTED" -> "The photo has strong indoor evidence. Retake outdoors.$scores"
            "RETAKE_REQUIRED" -> "Evidence is unclear. Return and take a wider outdoor photo.$scores"
            "OUTDOOR_CONFIRMATION" -> "Evidence is still unclear after a retake.$scores"
            "NO_CANDIDATE" -> "No eligible element. Return and retake with the subject centered."
            "CAMERA_DISABLED" -> "Android blocked camera access for Re:World. Check the app camera permission in Android settings, then return and try again."
            "CAMERA_TIMEOUT" -> "The camera preview did not start. Return and try again after closing other camera apps."
            "CAMERA_ERROR" -> "The camera could not open. Return and try again."
            "PERMISSION_DENIED" -> "Camera permission is required. You can enable it in Android settings."
            "INVALID_STATE" -> "The exploration session is no longer active."
            "BUSY" -> "The vision worker is busy. Return and try again."
            "STORAGE_ERROR" -> "The journal did not confirm the write. Retry the same choice."
            else -> "Could not complete the photo. Return and try again."
        }
        data.optJSONArray("elementScores")?.let { readings ->
            val lines = (0 until readings.length()).map { index ->
                val entry = readings.getJSONObject(index)
                "%s %.3f".format(java.util.Locale.ROOT, entry.getString("essence"), entry.getDouble("score"))
            }.chunked(2).joinToString("\n") { it.joinToString("   ·   ") }
            actions.addView(TextView(this).apply {
                text = "Weighted element scores\n$lines"
                textSize = 15f
                setTextColor(INK)
                setPadding(dp(12), dp(8), dp(12), dp(8))
            })
        }
        if (state in setOf("MATCH", "PENDING_CONFIRMATION", "STORAGE_ERROR") && candidates != null) {
            for (i in 0 until candidates.length()) {
                val candidate: JSONObject = candidates.getJSONObject(i)
                val name = candidate.getString("essence")
                button("Save $name · %.2f".format(candidate.getDouble("score"))) {
                    val reply = coordinator.confirm(captureId, name)
                    if (reply.code != "OK") status.text = reply.message
                }
            }
        }
        if (state == "OUTDOOR_CONFIRMATION") button("Confirm I am outdoors") {
            val reply = coordinator.confirmOutdoor(captureId)
            if (reply.code != "OK") status.text = reply.message
        }
    }

    private fun button(label: String, action: () -> Unit) {
        actions.addView(actionButton(label, true, action))
    }

    private fun dp(value: Int) = (resources.displayMetrics.density * value + .5f).toInt()

    private fun rounded(color: Int) = GradientDrawable().apply {
        setColor(color)
        cornerRadius = dp(14).toFloat()
    }

    private fun actionButton(label: String, primary: Boolean, action: () -> Unit) = Button(this).apply {
        text = label
        isAllCaps = false
        textSize = 15f
        typeface = Typeface.create("sans-serif-medium", Typeface.NORMAL)
        setTextColor(if (primary) Color.WHITE else GREEN)
        val tone = if (primary) GREEN else SOFT
        val enabled = intArrayOf(android.R.attr.state_enabled)
        background = RippleDrawable(ColorStateList.valueOf(0x247D9A83), rounded(tone), null)
        backgroundTintList = ColorStateList(arrayOf(enabled, intArrayOf()),
            intArrayOf(tone, Color.rgb(109, 130, 116)))
        minHeight = dp(49)
        elevation = 0f
        stateListAnimator = null
        layoutParams = LinearLayout.LayoutParams(-1, -2).apply { topMargin = dp(7) }
        setOnClickListener { action() }
    }

    private companion object {
        val PAPER = Color.rgb(243, 245, 239)
        val SOFT = Color.rgb(231, 239, 231)
        val INK = Color.rgb(29, 48, 39)
        val MUTED = Color.rgb(80, 100, 86)
        val GREEN = Color.rgb(39, 90, 67)
    }

    private fun returnToHost() {
        val reply = coordinator.cancel(captureId)
        if (reply.code == "BUSY") { status.text = reply.message; return }
        returned = true
        finish()
    }

    override fun onDestroy() {
        main.removeCallbacks(redraw)
        main.removeCallbacks(previewTimeout)
        provider?.unbindAll()
        if (::coordinator.isInitialized && isFinishing && !returned)
            coordinator.cancel(captureId)
        super.onDestroy()
    }

    /** Draws the same centered crop fraction used for inference on CameraX's shared viewport. */
    private class Guide(context: android.content.Context, private val fraction: Float) : View(context) {
        private val paint = Paint(Paint.ANTI_ALIAS_FLAG).apply {
            color = Color.WHITE; style = Paint.Style.STROKE; strokeWidth = 5f
        }
        override fun onDraw(canvas: Canvas) {
            val margin = (1f - fraction) / 2f
            canvas.drawRect(width * margin, height * margin, width * (1 - margin), height * (1 - margin), paint)
        }
    }
}
