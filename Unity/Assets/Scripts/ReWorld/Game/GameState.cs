using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Linq;
using ReWorld.Contracts;

namespace ReWorld.Game
{
    // Only the reducer owns this DTO. A detached copy crosses each transaction and snapshot boundary.
    internal sealed class GameState
    {
        internal static readonly JsonSerializerSettings Wire = new JsonSerializerSettings
        {
            DateParseHandling = DateParseHandling.None,
            Converters = { new StringEnumConverter() },
            ObjectCreationHandling = ObjectCreationHandling.Replace
        };

        public int schemaVersion = 1;
        public RealityMode mode;
        public string zoneId;
        public long revision;
        public long lastEventSequence;
        public Balance balance = new Balance();
        public Dictionary<string, DailyProgress> dailyTasks = new Dictionary<string, DailyProgress>();
        public Progress lifetime = new Progress();
        public Dictionary<string, Progress> seasonal = new Dictionary<string, Progress>();
        public Dictionary<string, string> habitatAchievements = new Dictionary<string, string>();
        public HashSet<string> unlockedBlueprintIds = new HashSet<string>();
        public List<string> pinnedBlueprintIds = new List<string>();
        public Dictionary<string, long> processedEventIds = new Dictionary<string, long>();
        public HashSet<string> processedCommandIds = new HashSet<string>();
        public HashSet<string> captureIds = new HashSet<string>();
        public Dictionary<string, CaptureReward> captureRewards = new Dictionary<string, CaptureReward>();
        public Dictionary<string, SessionRewards> sessionRewards = new Dictionary<string, SessionRewards>();
        public WorldState world = new WorldState();
        public Dictionary<string, int> inventory = new Dictionary<string, int>();
        public string debugDate;
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public DebugWalk debugWalk;

        internal static GameState Create(GameCatalog catalog, RealityMode mode, string zoneId)
        {
            var initial = catalog.Economy["initial"];
            var state = new GameState { mode = mode, zoneId = zoneId };
            state.balance.vitality = initial.Value<long>("vitality");
            state.balance.land = initial.Value<long>("land");
            foreach (Essence essence in Enum.GetValues(typeof(Essence)))
                state.balance.essence.Add(essence.ToString(), initial.Value<long>("essencePerType"));
            int size = catalog.Economy.Value<int>("initialIslandSize");
            for (int z = 0; z < size; z++)
                for (int x = 0; x < size; x++)
                    state.world.tiles.Add(WorldState.Key(x, z), Terrain.GRASS);
            return state;
        }

        internal string Serialize() => JsonConvert.SerializeObject(this, Wire);
        internal GameState Copy() => Deserialize(Serialize());
        internal JObject Snapshot() => (JObject)RealityEvent.ReadJson(Serialize());

        internal static GameState Deserialize(string json) =>
            JsonConvert.DeserializeObject<GameState>(json, Wire) ?? throw new FormatException("Missing game state.");

        internal void Validate(RealityMode expected)
        {
            if (schemaVersion != 1 || mode != expected || revision < 0 || lastEventSequence < 0 ||
                string.IsNullOrWhiteSpace(zoneId) || balance == null || !balance.HasNonNegativeAmounts() ||
                balance.essence == null || balance.essence.Count != Enum.GetValues(typeof(Essence)).Length ||
                Enum.GetValues(typeof(Essence)).Cast<Essence>().Any(e =>
                    !balance.essence.ContainsKey(e.ToString())) ||
                dailyTasks == null || lifetime == null || seasonal == null || habitatAchievements == null ||
                unlockedBlueprintIds == null || pinnedBlueprintIds == null || processedEventIds == null ||
                processedCommandIds == null || captureIds == null || world?.tiles == null ||
                world.tiles.Count == 0 || world.placements == null ||
                inventory == null || inventory.Values.Any(quantity => quantity <= 0) ||
                processedEventIds.Values.Any(sequence => sequence <= 0 || sequence > lastEventSequence) ||
                (expected == RealityMode.NORMAL && lastEventSequence != processedEventIds.Count))
                throw new FormatException("Invalid game save structure.");
        }
    }

    // Optional in v1 saves. Only the isolated DEBUG reducer writes this simulated session.
    internal sealed class DebugWalk
    {
        public string id;
        public SessionStatus state;
        public long activeSeconds;
        public int newRegions;
        public string currentRegionId;
        public string lastDiscovery;
    }

    internal sealed class CaptureReward
    {
        public string essence;
        public int amount;
        public int land;
        public string duplicateStatus;
    }

    internal sealed class SessionRewards
    {
        public long vitality;
        public long land;
        public int discoveries;
        public Dictionary<string, long> essence = new Dictionary<string, long>();
        public HashSet<string> blueprints = new HashSet<string>();
    }

    internal sealed class Balance
    {
        public long vitality;
        public long land;
        public Dictionary<string, long> essence = new Dictionary<string, long>();

        internal bool HasNonNegativeAmounts() =>
            vitality >= 0 && land >= 0 && essence != null && essence.Values.All(value => value >= 0);
    }

    internal sealed class DailyProgress
    {
        public Dictionary<string, int> secondsBySession = new Dictionary<string, int>();
        public int uniqueDiscoveries;
        public int rewardedCaptures;
        public int newRegions;
        public HashSet<string> completed = new HashSet<string>();
        [JsonIgnore] internal long ActiveSeconds => secondsBySession.Values.Sum(value => (long)value);
    }

    internal sealed class Progress
    {
        public Dictionary<string, int> discoveries = new Dictionary<string, int>();
        public Dictionary<string, Dictionary<string, int>> context = new Dictionary<string, Dictionary<string, int>>();
        public HashSet<string> regions = new HashSet<string>();
        public HashSet<string> activeDays = new HashSet<string>();
        [JsonIgnore] internal int TotalDiscoveries => discoveries.Values.Sum();

        internal void RecordDiscovery(string essence, IEnumerable<string> tags)
        {
            discoveries[essence] = discoveries.GetValueOrDefault(essence) + 1;
            if (!context.TryGetValue(essence, out var counters))
                context[essence] = counters = new Dictionary<string, int>();
            foreach (string tag in tags.Distinct(StringComparer.Ordinal))
                counters[tag] = counters.GetValueOrDefault(tag) + 1;
        }
    }

    internal sealed class WorldState
    {
        public Dictionary<string, Terrain> tiles = new Dictionary<string, Terrain>();
        public Dictionary<string, Placement> placements = new Dictionary<string, Placement>();
        internal static string Key(int x, int z) => FormattableString.Invariant($"{x}:{z}");
    }

    internal sealed class Placement
    {
        public string assetId;
        public int x;
        public int z;
        public int quarterTurns;
    }
}
