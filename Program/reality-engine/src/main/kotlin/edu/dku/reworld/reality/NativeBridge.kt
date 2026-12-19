package edu.dku.reworld.reality

import android.content.Context
import edu.dku.reworld.reality.vision.VisionCoordinator
import edu.dku.reworld.reality.exploration.SessionCoordinator
import org.json.JSONException
import org.json.JSONObject

/** Keep WP01's static JNI entry point and wire envelope. */
object NativeBridge {
    @Volatile private var app: Context? = null
    private val host = BridgeHost { app?.let(NativeRuntime::openNormal) }

    internal fun attach(context: Context) {
        app = context.applicationContext
    }

    /** WP03/04 can register short handlers after NORMAL initialization. */
    fun runtimeOrNull(): NativeRuntime? = host.runtime

    @Volatile private var vision: VisionCoordinator? = null
    fun visionOrNull(): VisionCoordinator? = vision
    @Volatile private var session: SessionCoordinator? = null
    fun sessionOrNull(): SessionCoordinator? = session

    @Synchronized
    private fun attachVision() {
        if (vision == null) {
            val context = app ?: return
            val runtime = host.runtime ?: return
            val visionLayer = VisionCoordinator(context, runtime).also { it.register() }
            val sessionLayer = SessionCoordinator(context, runtime, visionLayer).also { it.register() }
            runtime.register("requestPermissions", sessionLayer::permissions)
            session = sessionLayer
            vision = visionLayer
        }
    }

    @JvmStatic
    fun request(operation: String, argumentsJson: String): String {
        val response = host.request(operation, argumentsJson)
        if (operation == "initialize" && response.code == "OK") attachVision()
        return response.wire()
    }
}

internal class BridgeHost(private val open: () -> NativeRuntime?) {
    @Volatile var runtime: NativeRuntime? = null
        private set

    private val core = setOf("initialize", "getCapabilities", "readPendingEvents", "ackEvents", "getDiagnostics")

    fun request(operation: String, argumentsJson: String): NativeReply {
        if (operation !in core && operation !in NativeRuntime.delegatedOperations)
            return NativeReply("UNKNOWN_OPERATION", operation)
        val args = try {
            JSONObject(argumentsJson)
        } catch (_: JSONException) {
            return NativeReply("INVALID_FIELD", "arguments")
        }
        if (operation == "initialize") return initialize(args)
        if (operation == "getCapabilities") return NativeReply("OK", data = JSONObject()
            .put("provider", "NATIVE").put("eventSchemaVersion", 1).put("captureAvailable", runtime?.hasHandler("beginVerificationCapture") == true)
            .put("eventStoreAvailable", runtime?.eventStoreAvailable() == true))

        val current = runtime ?: return NativeReply("INVALID_STATE", "initialize NORMAL first")
        return try {
            when (operation) {
                "readPendingEvents" -> {
                    val limit = args.opt("limit") as? Int ?: return NativeReply("INVALID_FIELD", "limit")
                    current.readPendingEvents(limit)
                }
                "ackEvents" -> {
                    val values = args.optJSONArray("ids") ?: return NativeReply("INVALID_FIELD", "ids")
                    if (values.length() > 128) return NativeReply("INVALID_FIELD", "ids")
                    val ids = (0 until values.length()).map {
                        values.opt(it) as? String ?: return NativeReply("INVALID_FIELD", "ids")
                    }
                    current.acknowledgeEvents(ids)
                }
                "getDiagnostics" -> NativeReply("OK", data = JSONObject().put("snapshot", current.diagnostics()))
                else -> current.delegate(operation, args)
            }
        } catch (error: ContractException) {
            NativeReply(error.code, error.message.orEmpty())
        } catch (error: Exception) {
            NativeReply("INTERNAL_ERROR", error.javaClass.simpleName)
        }
    }

    @Synchronized
    private fun initialize(args: JSONObject): NativeReply {
        val version = args.opt("schemaVersion") as? Int ?: return NativeReply("INVALID_FIELD", "schemaVersion")
        if (version != 1) return NativeReply("UNSUPPORTED_VERSION", "schemaVersion")
        if (args.opt("mode") != "NORMAL") return NativeReply("INVALID_FIELD", "mode")
        if (runtime == null)
            runtime = open() ?: return NativeReply("NATIVE_UNAVAILABLE", "Android context unavailable")
        return NativeReply("OK", data = JSONObject().put("provider", "NATIVE").put("mode", "NORMAL"))
    }
}
