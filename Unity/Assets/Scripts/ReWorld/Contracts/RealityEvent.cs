using System;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ReWorld.Contracts
{
    public enum RealityMode { NORMAL, DEBUG }
    public enum EventType
    {
        SESSION_STARTED, SESSION_PAUSED, SESSION_RESUMED, ACTIVITY_CHECKPOINT,
        REGION_DISCOVERED, DISCOVERY_CONFIRMED, SESSION_ENDED
    }
    public enum Essence { FLORA, AQUA, TERRA, SKY, LIFE, CULTURE }
    public enum DuplicateStatus { UNIQUE, SUSPECTED, EXACT }
    public enum SessionStatus { IDLE, VERIFYING, ACTIVE, PAUSED, ENDING, ENDED, FAILED }
    public enum Rarity { COMMON, UNCOMMON, RARE, EPIC, LEGENDARY }
    public enum Collection { BASE, WINTER }
    public enum Terrain { GRASS, SOIL, SAND, ROCK, WATER }

    public sealed class ContractException : FormatException
    {
        public string Code { get; }
        public ContractException(string code, string field) : base($"{code}: {field}") => Code = code;
    }

    /// <summary>Validates the wire envelope and keeps the event payload available to later work packages.</summary>
    public sealed class RealityEvent
    {
        public string EventId { get; }
        public long Sequence { get; }
        public EventType Type { get; }
        public RealityMode Mode { get; }
        public string SessionId { get; }
        public string OccurredAtUtc { get; }
        public string GameDate { get; }
        public JObject Payload { get; }

        private const string IdPattern = @"\A[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\z";
        private const string RegionPattern = @"\Agrid-v1:-?[0-9]{1,9}:-?[0-9]{1,9}\z";
        private const string PhotoPattern = @"\Aprivate/discoveries/[a-zA-Z0-9_-]+\.[a-zA-Z0-9]+\z";
        private const string UtcPattern = @"\A[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(?:\.[0-9]{1,9})?Z\z";

        private RealityEvent(JObject json)
        {
            long version = Integer(json, "schemaVersion");
            if (version != 1) throw new ContractException("UNSUPPORTED_VERSION", "schemaVersion");

            EventId = Match(json, "eventId", IdPattern);
            Sequence = Integer(json, "sequence");
            if (Sequence <= 0) throw Invalid("sequence");
            Type = Member<EventType>(json, "eventType");
            Mode = Member<RealityMode>(json, "mode");
            SessionId = Match(json, "sessionId", IdPattern);
            OccurredAtUtc = Match(json, "occurredAtUtc", UtcPattern);
            GameDate = Match(json, "gameDate", @"\A[0-9]{4}-[0-9]{2}-[0-9]{2}\z");
            // Validate the Gregorian date and clock, preserving up to nine UTC fraction digits on the wire.
            if (!DateTime.TryParseExact(OccurredAtUtc.Substring(0, 19), "yyyy-MM-dd'T'HH:mm:ss",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) throw Invalid("occurredAtUtc");
            if (!DateTime.TryParseExact(GameDate, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out _)) throw Invalid("gameDate");

            Payload = (JObject)(json["payload"] as JObject ?? throw Invalid("payload")).DeepClone();
            ValidatePayload();
        }

        public static RealityEvent Parse(JObject json) => new RealityEvent(json ?? throw Invalid("event"));

        // Keep timestamp strings lexical when reading both fixtures and native payloads.
        public static JToken ReadJson(string json)
        {
            using var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None };
            var value = JToken.ReadFrom(reader);
            if (reader.Read()) throw new JsonReaderException("Unexpected content after JSON value.");
            return value;
        }

        private void ValidatePayload()
        {
            switch (Type)
            {
                case EventType.SESSION_STARTED:
                    var verification = Str(Payload, "verificationStatus");
                    if (verification != "MODEL_SUPPORTED" && verification != "USER_CONFIRMED")
                        throw Invalid("verificationStatus");
                    break;
                case EventType.ACTIVITY_CHECKPOINT:
                    long duration = Integer(Payload, "activeSeconds");
                    if (duration < 0 || duration > int.MaxValue) throw Invalid("activeSeconds");
                    break;
                case EventType.REGION_DISCOVERED:
                    Match(Payload, "regionId", RegionPattern);
                    break;
                case EventType.DISCOVERY_CONFIRMED:
                    Match(Payload, "captureId", IdPattern);
                    Member<Essence>(Payload, "primaryEssence");
                    Member<DuplicateStatus>(Payload, "duplicateStatus");
                    var score = Payload["classificationScore"];
                    if (score?.Type != JTokenType.Integer && score?.Type != JTokenType.Float)
                        throw Invalid("classificationScore");
                    double value = score.Value<double>();
                    if (double.IsNaN(value) || value < 0 || value > 1) throw Invalid("classificationScore");
                    if (Payload["regionId"] is JToken region && region.Type != JTokenType.Null)
                        Match(Payload, "regionId", RegionPattern);
                    Match(Payload, "photoRef", PhotoPattern);
                    if (!(Payload["contextTags"] is JArray tags)) throw Invalid("contextTags");
                    foreach (var tag in tags)
                        if (tag.Type != JTokenType.String || string.IsNullOrWhiteSpace(tag.Value<string>()))
                            throw Invalid("contextTags");
                    break;
            }
        }

        private static string Str(JObject json, string key) =>
            json[key]?.Type == JTokenType.String ? json[key].Value<string>() : throw Invalid(key);

        private static long Integer(JObject json, string key)
        {
            if (json[key]?.Type != JTokenType.Integer) throw Invalid(key);
            return long.TryParse(json[key].ToString(Formatting.None), NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out long value) ? value : throw Invalid(key);
        }

        private static string Match(JObject json, string key, string pattern)
        {
            string value = Str(json, key);
            return Regex.IsMatch(value, pattern) ? value : throw Invalid(key);
        }

        private static T Member<T>(JObject json, string key) where T : struct, Enum
        {
            string token = Str(json, key);
            if (!Enum.TryParse<T>(token, false, out var value) || !string.Equals(value.ToString(), token, StringComparison.Ordinal))
                throw Invalid(key);
            return value;
        }

        private static ContractException Invalid(string field) => new ContractException("INVALID_FIELD", field);
    }
}
