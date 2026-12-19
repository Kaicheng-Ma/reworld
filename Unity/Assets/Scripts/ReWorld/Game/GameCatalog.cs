using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using ReWorld.Contracts;

namespace ReWorld.Game
{
    /// <summary>Loads the shared, versioned gameplay configuration once for a game runtime.</summary>
    public sealed class GameCatalog
    {
        public static readonly IReadOnlyList<string> ConfigNames =
            Array.AsReadOnly(new[] { "economy", "assets", "blueprints", "seasons", "habitats" });

        internal readonly JObject Economy;
        internal readonly Dictionary<string, JObject> Assets;
        internal readonly Dictionary<string, JObject> Blueprints;
        internal readonly Dictionary<string, JObject> Windows;
        internal readonly HashSet<string> Habitats;
        private readonly JObject habitatConfiguration;
        internal readonly int MaxPinned;
        internal readonly int EffectiveDaySeconds;

        private GameCatalog(IReadOnlyDictionary<string, string> files)
        {
            JObject Read(string name)
            {
                var document = (JObject)RealityEvent.ReadJson(files[name]);
                if (document.Value<int>("schemaVersion") != 1)
                    throw new FormatException($"Unsupported configuration version: {name}");
                return document;
            }

            Economy = Read("economy");
            Assets = Index(Read("assets"), "assets", "assetId");
            var blueprintFile = Read("blueprints");
            Blueprints = Index(blueprintFile, "blueprints", "blueprintId");
            Windows = Index(Read("seasons"), "windows", "id");
            habitatConfiguration = Read("habitats");
            Habitats = new HashSet<string>(Index(habitatConfiguration, "rules", "id").Keys, StringComparer.Ordinal);
            MaxPinned = Positive(blueprintFile, "maxPinned");
            EffectiveDaySeconds = Positive(Economy, "effectiveDaySeconds");
            if (Positive(Economy, "initialIslandSize") > Positive(Economy, "maxIslandSize"))
                throw new FormatException("Initial island exceeds configured bounds.");
            int previous = 0;
            foreach (JObject tier in Economy["captureTiers"])
            {
                int through = Positive(tier, "through");
                if (through <= previous) throw new FormatException("Capture tiers must increase.");
                Nonnegative(tier, "uniqueEssence");
                Nonnegative(tier, "suspectedEssence");
                Nonnegative(tier, "land");
                previous = through;
            }
        }

        public static GameCatalog Load(IReadOnlyDictionary<string, string> files) => new GameCatalog(files);

        public int MaxIslandSize => Economy.Value<int>("maxIslandSize");
        public IReadOnlyList<string> AssetIds => Assets.Keys.ToArray();
        public JObject DescribeHabitatRules() => (JObject)habitatConfiguration.DeepClone();

        public JObject DescribeAsset(string assetId) =>
            assetId != null && Assets.TryGetValue(assetId, out var asset) ? (JObject)asset.DeepClone() : null;

        internal IEnumerable<JObject> Tasks => Economy["dailyTasks"].OfType<JObject>();
        internal JObject Tier(int ordinal) => Economy["captureTiers"].OfType<JObject>()
            .FirstOrDefault(tier => ordinal <= tier.Value<int>("through"));

        internal bool IsInWindow(string window, DateTime date)
        {
            var rule = Windows[window];
            int Ordinal(JToken point)
            {
                int month = point.Value<int>("month");
                int day = point.Value<bool?>("lastDay") == true
                    ? DateTime.DaysInMonth(date.Year, month) : point.Value<int>("day");
                return month * 100 + day;
            }
            int start = Ordinal(rule["start"]);
            int end = Ordinal(rule["end"]);
            int current = date.Month * 100 + date.Day;
            return start <= end ? current >= start && current <= end : current >= start || current <= end;
        }

        internal static DateTime ParseDate(string date) =>
            DateTime.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None);

        private static Dictionary<string, JObject> Index(JObject file, string array, string key) =>
            file[array].OfType<JObject>().ToDictionary(row => row.Value<string>(key), StringComparer.Ordinal);

        private static int Positive(JToken json, string name)
        {
            int amount = Nonnegative(json, name);
            return amount > 0 ? amount : throw new FormatException($"Expected a positive {name}.");
        }

        private static int Nonnegative(JToken json, string name) =>
            json[name]?.Type == JTokenType.Integer && json.Value<int>(name) >= 0
                ? json.Value<int>(name) : throw new FormatException($"Invalid {name}.");
    }
}
