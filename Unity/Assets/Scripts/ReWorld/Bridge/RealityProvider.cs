using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ReWorld.Contracts;
using UnityEngine;

namespace ReWorld.Bridge
{
    /// <summary>Passes the documented operation names across native and development providers.</summary>
    public interface IRealityProvider
    {
        BridgeReply Request(string operation, JObject arguments = null);
    }

    public sealed class BridgeReply
    {
        public string Code { get; }
        public string Message { get; }
        public JObject Data { get; }
        public bool IsSuccess => Code == "OK";

        public BridgeReply(string code, string message = "", JObject data = null)
        {
            Code = code;
            Message = message;
            Data = data;
        }

        internal static BridgeReply Parse(string wire)
        {
            if (RealityEvent.ReadJson(wire) is JObject json && json["code"]?.Type == JTokenType.String
                && !string.IsNullOrWhiteSpace(json["code"].Value<string>()))
                return new BridgeReply(json["code"].Value<string>(), json["message"]?.Value<string>(), json["data"] as JObject);
            return new BridgeReply("INVALID_RESPONSE");
        }
    }

    public sealed class AndroidRealityProvider : IRealityProvider
    {
        public BridgeReply Request(string operation, JObject arguments = null)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using var bridge = new AndroidJavaClass("edu.dku.reworld.reality.NativeBridge");
                return BridgeReply.Parse(bridge.CallStatic<string>("request", operation,
                    (arguments ?? new JObject()).ToString(Formatting.None)));
            }
            catch (AndroidJavaException error)
            {
                return new BridgeReply("NATIVE_UNAVAILABLE", error.Message);
            }
            catch (JsonException error)
            {
                return new BridgeReply("INVALID_RESPONSE", error.Message);
            }
#else
            return new BridgeReply("NATIVE_UNAVAILABLE", "Android runtime required");
#endif
        }
    }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
    /// <summary>Accepts DEBUG events only and retains them until explicitly acknowledged.</summary>
    public sealed class DebugRealityProvider : IRealityProvider
    {
        private readonly List<JObject> pending;
        private bool initialized;

        public DebugRealityProvider(IEnumerable<JObject> events)
        {
            pending = events.Select(value => (Event: RealityEvent.Parse(value), Wire: value))
                .Where(pair => pair.Event.Mode == RealityMode.DEBUG)
                .OrderBy(pair => pair.Event.Sequence)
                .Select(pair => (JObject)pair.Wire.DeepClone()).ToList();
        }

        public BridgeReply Request(string operation, JObject arguments = null)
        {
            arguments ??= new JObject();
            switch (operation)
            {
                case "initialize":
                    if (arguments["schemaVersion"]?.Type != JTokenType.Integer)
                        return new BridgeReply("INVALID_FIELD", "schemaVersion");
                    if (arguments["schemaVersion"].ToString(Formatting.None) != "1")
                        return new BridgeReply("UNSUPPORTED_VERSION", "schemaVersion");
                    if (arguments["mode"]?.Type != JTokenType.String || arguments["mode"].Value<string>() != "DEBUG")
                        return new BridgeReply("INVALID_FIELD", "mode");
                    initialized = true;
                    return Identity();
                case "getCapabilities":
                    return Identity();
                case "readPendingEvents":
                    if (!initialized) return new BridgeReply("INVALID_STATE", "initialize DEBUG first");
                    if (arguments["limit"]?.Type != JTokenType.Integer ||
                        !int.TryParse(arguments["limit"].ToString(Formatting.None), out int limit) || limit < 1 || limit > 128)
                        return new BridgeReply("INVALID_FIELD", "limit");
                    return new BridgeReply("OK", data: new JObject
                    {
                        ["events"] = new JArray(pending.Take(limit).Select(value => value.DeepClone()))
                    });
                case "ackEvents":
                    if (!initialized) return new BridgeReply("INVALID_STATE", "initialize DEBUG first");
                    if (!(arguments["ids"] is JArray ids) || ids.Any(value => value.Type != JTokenType.String))
                        return new BridgeReply("INVALID_FIELD", "ids");
                    var accepted = new HashSet<string>(ids.Values<string>(), StringComparer.Ordinal);
                    pending.RemoveAll(row => accepted.Contains(row.Value<string>("eventId")));
                    return new BridgeReply("OK");
                default:
                    return new BridgeReply("NOT_IMPLEMENTED", operation);
            }
        }

        private static BridgeReply Identity() =>
            new BridgeReply("OK", data: new JObject { ["provider"] = "MOCK", ["mode"] = "DEBUG", ["eventSchemaVersion"] = 1 });
    }
#endif
}
