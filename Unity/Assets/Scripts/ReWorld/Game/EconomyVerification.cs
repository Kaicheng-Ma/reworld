#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;
using ReWorld.Bridge;
using ReWorld.Contracts;

namespace ReWorld.Game
{
    /// <summary>Runs deterministic cases against the same reducer, save writer and bridge pump as the player.</summary>
    public static class EconomyVerification
    {
        public static int Run(GameCatalog catalog, string directory, Action<string> report)
        {
            var checks = new (string name, Action<Scenario> run)[]
            {
                ("T08 activity thresholds, session maxima, midnight and global region dedup", Activity),
                ("T09 global tiers, exact and suspected duplicates and cap", Captures),
                ("T12 base, winter, Christmas and historical habitat qualification", Blueprints),
                ("T13 world cost, occupancy, validator veto, inventory and pins", World),
                ("T15 failed write, sequence gap, ACK retry, restart and readable backup", Durability),
                ("T19 separate save and debug-only input", Isolation),
                ("T19 custom debug input and simulated walk across restart", DebugWalk)
            };
            foreach (var item in checks)
            {
                var scene = new Scenario(catalog, Path.Combine(directory, Guid.NewGuid().ToString("N")));
                item.run(scene);
                report("PASS " + item.name);
            }
            return checks.Length;
        }

        private static void Activity(Scenario s)
        {
            using var game = GameEngine.OpenDebug(s.Catalog, s.Directory);
            Expect(Value(game, "vitality") == 10 && Value(game, "land") == 0 &&
                game.Snapshot()["world"]["tiles"].Count() == 16 && game.Snapshot()["unlockedBlueprintIds"].Count() == 0, "initial island");
            s.Time(game, 299);
            Expect(Value(game, "vitality") == 10, "4:59");
            s.Time(game, 300);
            Expect(Value(game, "vitality") == 20, "5:00");
            s.Time(game, 300); s.Time(game, 12);
            s.Time(game, 600, session: Id(8001));
            Expect(Value(game, "vitality") == 30 && game.Snapshot()["dailyTasks"][s.Date].Value<long>("activeSeconds") == 900, "15:00 across sessions");
            s.Time(game, 1200);
            Expect(Value(game, "vitality") == 40, "30:00");
            s.Region(game, 1); s.Region(game, 2);
            s.Capture(game, "FLORA"); s.Capture(game, "AQUA"); s.Capture(game, "TERRA");
            Expect(Value(game, "vitality") == 60, "daily vitality cap 50 over initial 10");
            string tomorrow = "2026-12-18";
            s.Time(game, 299, tomorrow); s.Region(game, 1, tomorrow);
            Expect(Value(game, "vitality") == 60, "midnight resets the day's time and never rewards old cells");
            s.Time(game, 300, tomorrow);
            Expect(Value(game, "vitality") == 70, "next date rewards independently");
        }

        private static void Captures(Scenario s)
        {
            using var game = GameEngine.OpenDebug(s.Catalog, s.Directory);
            s.Capture(game, "FLORA", "EXACT");
            var exact = game.Snapshot()["captureRewards"][Id(5000)];
            Expect(Value(game, "land") == 0 && exact.Value<int>("amount") == 0 &&
                exact.Value<int>("land") == 0, "exact duplicate records zero reward");
            for (int i = 1; i <= 17; i++)
            {
                s.Capture(game, i % 2 == 1 ? "FLORA" : "AQUA");
                int earned = Math.Min(i, 8) * 3 + Math.Max(0, Math.Min(i, 16) - 8) * 2;
                Expect(((JObject)game.Snapshot()["balance"]["essence"]).Properties().Sum(p => p.Value.Value<long>()) == earned &&
                    Value(game, "land") == Math.Min(i, 16), $"reward tier at {i}");
            }
            Expect(game.Snapshot()["dailyTasks"][s.Date].Value<int>("uniqueDiscoveries") == 17, "17th advances discovery");
            s.Capture(game, "LIFE", "SUSPECTED", "2026-12-18");
            Expect(Value(game, "land") == 17 && game.Snapshot()["balance"]["essence"].Value<long>("LIFE") == 1 &&
                game.Snapshot()["lifetime"]["discoveries"]["LIFE"] == null, "suspected pays once without primary progress");
            var replay = s.Wire(EventType.DISCOVERY_CONFIRMED, CapturePayload("LIFE", "UNIQUE", Id(774)));
            s.Inject(game, replay);
            Expect(game.InjectDebugEvent(replay).Code == "REPLAY", "same event ID replay");
            var secondId = s.Wire(EventType.DISCOVERY_CONFIRMED, CapturePayload("LIFE", "UNIQUE", Id(774)));
            s.Inject(game, secondId);
            var settled = game.Snapshot();
            var receipt = settled["captureRewards"][Id(774)];
            var walk = settled["sessionRewards"][Id(8000)];
            Expect(settled["lifetime"]["discoveries"].Value<int>("LIFE") == 1 &&
                receipt.Value<int>("amount") == 0 && receipt.Value<int>("land") == 0 &&
                walk.Value<int>("discoveries") == 19 && walk.Value<int>("land") == 17 &&
                settled["captureRewards"][Id(5001)].Value<int>("amount") == 3,
                "saved receipt and session totals exclude replay and exact duplicates");
            // Read the committed file through the normal deserializer while the writer remains idle.
            var disk = GameState.Deserialize(File.ReadAllText(Path.Combine(s.Directory, "game-v1.debug.json"))).Snapshot();
            Expect(JToken.DeepEquals(disk["captureRewards"][Id(774)], receipt) &&
                JToken.DeepEquals(disk["sessionRewards"][Id(8000)], walk), "reward receipts survive save and reload");
        }

        private static void Blueprints(Scenario s)
        {
            using var game = GameEngine.OpenDebug(s.Catalog, s.Directory);
            game.WorldPort = new VisualPort();
            s.Capture(game, "FLORA", date: "2026-07-12", tag: "FESTIVE_DECORATION");
            Expect(Has(game, "broadleaf_tree") && !Has(game, "snowpine"), "base in July, winter stays locked");
            s.Capture(game, "FLORA", date: "2026-12-14");
            s.Capture(game, "CULTURE", date: "2026-12-14", tag: "FESTIVE_DECORATION");
            Expect(Has(game, "snowpine") && Has(game, "winter_lantern") && !Has(game, "festive_tree"), "Dec 14 excludes Christmas");
            s.Capture(game, "FLORA", date: "2026-12-15", tag: "FESTIVE_DECORATION");
            Expect(!Has(game, "festive_tree"), "background tag cannot substitute for Culture");
            s.Capture(game, "CULTURE", date: "2026-12-15", tag: "FESTIVE_DECORATION");
            Expect(Has(game, "festive_tree"), "Dec 15 qualifies");
            s.Capture(game, "AQUA", date: "2028-02-29");
            s.Capture(game, "TERRA", date: "2028-02-29");
            s.Region(game, 2, "2028-02-29"); s.Region(game, 3, "2028-02-29");
            Expect(Has(game, "crystal_lake"), "February leap day and historic winter evidence");
            foreach (var day in new[] { "2028-02-27", "2028-02-28", "2028-02-29" }) s.Time(game, 300, day);
            Await(game, game.SetDebugDate("2028-02-29"));
            s.Command(game, "RECORD_HABITAT", new JObject { ["ruleId"] = "winter_habitat" });
            Expect(Has(game, "winter_wonderland"), "historical winter habitat unlock");
            s.Capture(game, "SKY"); s.Capture(game, "LIFE");
            s.Time(game, 300, "2028-03-01"); s.Time(game, 300, "2028-03-02");
            s.Command(game, "RECORD_HABITAT", new JObject { ["ruleId"] = "butterfly_habitat" });
            Expect(Has(game, "world_tree"), "six primary types, five active days and two habitat types");
            Await(game, game.SetDebugDate("2028-07-01"));
            Expect(Has(game, "festive_tree") && Has(game, "winter_wonderland"), "season-independent permanent ownership");
        }

        private static void World(Scenario s)
        {
            using var game = GameEngine.OpenDebug(s.Catalog, s.Directory);
            var port = new VisualPort();
            game.WorldPort = port;
            Await(game, game.SetDebugResources(0, 0));
            s.Time(game, 900);
            s.Capture(game, "FLORA"); s.Capture(game, "FLORA"); s.Capture(game, "AQUA"); s.Capture(game, "TERRA");
            Expect(Value(game, "vitality") == 30 && Value(game, "land") == 4, "casual player earnings");
            var tree = Place("broadleaf_tree", 0, 0);
            port.Visible = false;
            s.Command(game, "BUILD", tree, "ASSET_UNAVAILABLE");
            port.Visible = true;
            port.Outcome = "WORLD_REJECTED";
            s.Command(game, "BUILD", tree, "WORLD_REJECTED");
            Expect(Value(game, "vitality") == 30 && game.Snapshot()["world"]["placements"].Count() == 0, "atomic veto");
            port.Outcome = "OK";
            string treeId = s.Command(game, "BUILD", tree);
            s.Command(game, "BUILD", Place("flower_bed", 0, 0), "OCCUPIED");
            s.Command(game, "BUILD", Place("flower_bed", 1, 0));
            s.Command(game, "BUILD", Place("little_pond", 2, 0));
            s.Command(game, "EXPAND", new JObject { ["x"] = 8, ["z"] = 8 }, "NO_ADJACENT_LAND");
            s.Command(game, "EXPAND", new JObject { ["x"] = 4, ["z"] = 0 });
            Expect(Value(game, "vitality") == 2 && Value(game, "land") == 0 &&
                game.Snapshot()["balance"]["essence"].Value<long>("FLORA") == 2 &&
                game.Snapshot()["balance"]["essence"].Value<long>("TERRA") == 3 &&
                game.DescribeBlueprint("broadleaf_tree").Value<string>("status") == "NEEDS_RESOURCES", "casual player balance and permanent blueprint");
            s.Command(game, "REMOVE", new JObject { ["placementId"] = treeId });
            s.Command(game, "REDEPLOY", Place("broadleaf_tree", 0, 1));
            Expect(Value(game, "vitality") == 2 && game.Snapshot()["inventory"].Count() == 0, "no refunds or duplicate redeploy");
            var occupied = new JObject { ["x"] = 0, ["z"] = 1, ["terrain"] = "WATER" };
            s.Command(game, "TERRAFORM", occupied, "OCCUPIED");
            foreach (string id in new[] { "flower_bed", "little_pond", "rock_cluster" })
                s.Command(game, "PIN", new JObject { ["blueprintId"] = id });
            s.Command(game, "PIN", new JObject { ["blueprintId"] = "pine_tree" }, "PIN_LIMIT");
            Await(game, game.SetDebugResources(120, 10, Essence.AQUA, 20));
            Await(game, game.SetDebugResources(120, 10, Essence.TERRA, 20));
            Await(game, game.UnlockDebugBlueprint("emerald_falls"));
            string falls = s.Command(game, "BUILD", Place("emerald_falls", 2, 2));
            s.Command(game, "MOVE", new JObject { ["placementId"] = falls, ["x"] = 3, ["z"] = 2 }, "LAND_LOCKED");
            s.Command(game, "ROTATE", new JObject { ["placementId"] = falls, ["quarterTurns"] = 1 });
            s.Command(game, "TERRAFORM", new JObject { ["x"] = 4, ["z"] = 0, ["terrain"] = "ROCK" });
            s.Command(game, "TERRAFORM", new JObject { ["x"] = 4, ["z"] = 0, ["terrain"] = "GRASS" });
            Expect(Value(game, "land") == 8, "terrain target cost and no refund");
        }

        private static void Durability(Scenario s)
        {
            var bridge = new QueueProbe(s.Directory);
            var first = s.Wire(EventType.ACTIVITY_CHECKPOINT, new JObject { ["activeSeconds"] = 300 }, mode: RealityMode.NORMAL);
            var second = s.Wire(EventType.REGION_DISCOVERED, new JObject { ["regionId"] = "grid-v1:4:4" }, mode: RealityMode.NORMAL);
            var third = s.Wire(EventType.REGION_DISCOVERED, new JObject { ["regionId"] = "grid-v1:4:5" }, mode: RealityMode.NORMAL);
            bridge.Pending.Add(first); bridge.Pending.Add(third);
            int fail = 1;
            using (var game = GameEngine.OpenVerification(s.Catalog, s.Directory, bridge, () => Volatile.Read(ref fail) == 1))
            {
                Eventually(game, () => game.SaveStatus == "FAILED");
                Expect(bridge.AckAttempts == 0 && Value(game, "vitality") == 10, "no ACK or reward before a successful write");
                Volatile.Write(ref fail, 0);
                Eventually(game, () => bridge.Pending.Count == 1 && game.LastEventError?.Contains("SEQUENCE_GAP") == true);
                Expect(Value(game, "vitality") == 20 && bridge.AckAttempts >= 2, "prefix committed and busy ACK retried");
                bridge.Pending.Insert(0, second);
                Eventually(game, () => bridge.Pending.Count == 0);
                Expect(Value(game, "vitality") == 30, "missing sequence and suffix settle in order");
            }
            bridge.Pending.Add(first);
            using (var game = Reopen(() => GameEngine.OpenVerification(s.Catalog, s.Directory, bridge)))
            {
                Eventually(game, () => bridge.Pending.Count == 0);
                Expect(Value(game, "vitality") == 30 && game.Snapshot().Value<long>("lastEventSequence") == 3, "persisted replay");
            }
            File.WriteAllText(Path.Combine(s.Directory, "game-v1.normal.json"), "corrupt");
            using var recovered = Reopen(() => GameEngine.OpenVerification(s.Catalog, s.Directory, bridge));
            Expect(recovered.SaveStatus == "RECOVERY_REQUIRED" && Value(recovered, "vitality") == 20, "readable previous backup");
        }

        private static void Isolation(Scenario s)
        {
            var bridge = new QueueProbe(s.Directory);
            using var normal = GameEngine.OpenVerification(s.Catalog, s.Directory, bridge);
            var baseline = normal.Snapshot();
            using var debug = GameEngine.OpenDebug(s.Catalog, s.Directory);
            Await(debug, debug.SetDebugResources(900, 100, Essence.FLORA, 123));
            Await(debug, debug.UnlockDebugBlueprint());
            Await(debug, debug.SetDebugDate("2026-12-25"));
            s.Region(debug, 100);
            Expect(debug.GameDate == "2026-12-25" && Has(debug, "world_tree"), "explicit debug resources and date");
            var foreign = s.Wire(EventType.ACTIVITY_CHECKPOINT, new JObject { ["activeSeconds"] = 1800 }, mode: RealityMode.NORMAL);
            Expect(debug.InjectDebugEvent(foreign).Code == "MODE_MISMATCH", "normal events rejected by debug");
            bridge.Pending.Add(s.Wire(EventType.ACTIVITY_CHECKPOINT, new JObject { ["activeSeconds"] = 1800 }));
            normal.Tick();
            Expect(normal.LastEventError?.Contains("MODE_MISMATCH") == true && bridge.AckAttempts == 0 &&
                JToken.DeepEquals(baseline, normal.Snapshot()), "normal state rejects mock events");
            Await(debug, debug.ResetDebug());
            Expect(Value(debug, "vitality") == 10 && !Has(debug, "world_tree") &&
                File.Exists(Path.Combine(s.Directory, "game-v1.debug.json")) &&
                !File.Exists(Path.Combine(s.Directory, "game-v1.normal.json")), "mode-specific reset only");
        }

        private static void DebugWalk(Scenario s)
        {
            string sessionId;
            using (var game = GameEngine.OpenDebug(s.Catalog, s.Directory))
            {
                // Distinct values detect cross-wired inputs, including an incomplete resource update.
                var materials = ((Essence[])Enum.GetValues(typeof(Essence)))
                    .ToDictionary(key => key, key => 20L + (int)key);
                Await(game, game.SetDebugBalances(400, 50, materials));
                var balance = game.Snapshot()["balance"];
                Expect(Value(game, "vitality") == 400 && Value(game, "land") == 50 &&
                    materials.All(entry => balance["essence"].Value<long>(entry.Key.ToString()) == entry.Value),
                    "independent resource edits");
                materials[Essence.FLORA] = -1;
                Expect(game.SetDebugBalances(1, 1, materials).Code == "INVALID_FIELD" &&
                    JToken.DeepEquals(balance, game.Snapshot()["balance"]), "invalid resource edit is atomic");
                Expect(game.SetDebugDate("2026-02-30").Code == "INVALID_FIELD", "invalid date rejected");
                Await(game, game.SetDebugDate(s.Date));
                Expect(game.GameDate == s.Date, "custom date");
                Await(game, game.UnlockDebugBlueprint("world_tree"));
                Expect(Has(game, "world_tree") && game.Snapshot()["unlockedBlueprintIds"].Count() == 1, "single blueprint only");

                Await(game, game.SetDebugWalkState(SessionStatus.ACTIVE));
                Await(game, game.AddDebugWalkTime(300));
                Await(game, game.VisitDebugCell());
                Await(game, game.SetDebugWalkState(SessionStatus.PAUSED));
                Expect(game.AddDebugWalkTime(300).Code == "INVALID_STATE", "paused time is excluded");
                sessionId = game.Snapshot()["debugWalk"].Value<string>("id");
            }

            using var reopened = Reopen(() => GameEngine.OpenDebug(s.Catalog, s.Directory));
            var walk = reopened.Snapshot()["debugWalk"];
            Expect(walk.Value<string>("id") == sessionId && walk.Value<string>("state") == "PAUSED" &&
                walk.Value<long>("activeSeconds") == 300 && walk.Value<int>("newRegions") == 1 &&
                Value(reopened, "vitality") == 420, "simulated walk persisted");
            Await(reopened, reopened.SetDebugWalkState(SessionStatus.ACTIVE));
            var before = reopened.Snapshot();
            Await(reopened, reopened.SimulateDebugDiscoveryFailure());
            var after = reopened.Snapshot();
            Expect(JToken.DeepEquals(before["balance"], after["balance"]) &&
                before.Value<long>("lastEventSequence") == after.Value<long>("lastEventSequence") &&
                after["debugWalk"].Value<string>("lastDiscovery").Contains("No eligible element"),
                "failed classification has no event or rewards");
            Await(reopened, reopened.SimulateDebugDiscovery(Essence.FLORA, DuplicateStatus.UNIQUE));
            Await(reopened, reopened.SimulateDebugDiscovery(Essence.FLORA, DuplicateStatus.EXACT));
            Expect(Value(reopened, "land") == 51 && Value(reopened, "vitality") == 425, "unique and exact payouts");
            Await(reopened, reopened.SetDebugWalkState(SessionStatus.ENDED));
            Await(reopened, reopened.SetDebugWalkState(SessionStatus.ACTIVE));
            Expect(reopened.Snapshot()["debugWalk"].Value<string>("id") != sessionId &&
                reopened.Snapshot()["debugWalk"].Value<long>("activeSeconds") == 0, "new walk starts at zero");
            Await(reopened, reopened.SetDebugResources(long.MaxValue, 50));
            Await(reopened, reopened.SetDebugDate("2026-12-18"));
            Expect(reopened.AddDebugWalkTime(300).Code == "BALANCE_OVERFLOW" &&
                Value(reopened, "vitality") == long.MaxValue &&
                reopened.Snapshot()["debugWalk"].Value<long>("activeSeconds") == 0, "overflow leaves transaction intact");
        }

        private static GameEngine Reopen(Func<GameEngine> open)
        {
            var timer = Stopwatch.StartNew();
            for (;;)
            {
                try { return open(); }
                catch (InvalidOperationException) when (timer.ElapsedMilliseconds < 5000) { Thread.Sleep(5); }
            }
        }

        private static JObject CapturePayload(string essence, string status, string id, string tag = null) =>
            new JObject
            {
                ["captureId"] = id, ["primaryEssence"] = essence, ["duplicateStatus"] = status,
                ["contextTags"] = tag == null ? new JArray() : new JArray(tag), ["classificationScore"] = 0.91,
                ["photoRef"] = "private/discoveries/test.jpg"
            };

        private static JObject Place(string asset, int x, int z) =>
            new JObject { ["assetId"] = asset, ["x"] = x, ["z"] = z };

        private static string Id(int value) => FormattableString.Invariant($"10000000-0000-4000-8000-{value:D12}");
        private static long Value(GameEngine game, string resource) => game.Snapshot()["balance"].Value<long>(resource);
        private static bool Has(GameEngine game, string blueprint) =>
            game.Snapshot()["unlockedBlueprintIds"].Values<string>().Contains(blueprint);

        private static void Await(GameEngine game, CommandResult result)
        {
            Expect(result.Code == "PENDING", "pending transaction, got " + result.Code);
            Eventually(game, () => game.SaveStatus != "PENDING");
            Expect(game.SaveStatus == "SAVED", "save writer " + game.SaveStatus);
        }

        private static void Eventually(GameEngine game, Func<bool> done)
        {
            var timer = Stopwatch.StartNew();
            while (!done())
            {
                game.Tick();
                if (timer.ElapsedMilliseconds >= 5000) throw new InvalidOperationException("Timed out: " + game.LastEventError);
                Thread.Sleep(5);
            }
        }

        private static void Expect(bool condition, string operation)
        {
            if (!condition) throw new InvalidOperationException(operation);
        }

        private sealed class Scenario
        {
            internal readonly GameCatalog Catalog;
            internal readonly string Directory;
            internal readonly string Date = "2026-12-17";
            private int sequence;

            internal Scenario(GameCatalog catalog, string directory) { Catalog = catalog; Directory = directory; }

            internal JObject Wire(EventType kind, JObject payload, string date = null, string session = null,
                RealityMode mode = RealityMode.DEBUG) =>
                new JObject
                {
                    ["schemaVersion"] = 1, ["sequence"] = ++sequence, ["eventId"] = Id(sequence), ["mode"] = mode.ToString(),
                    ["eventType"] = kind.ToString(), ["sessionId"] = session ?? Id(8000),
                    ["occurredAtUtc"] = (date ?? Date) + "T12:00:00Z", ["gameDate"] = date ?? Date, ["payload"] = payload
                };

            internal void Inject(GameEngine game, JObject wire) => Await(game, game.InjectDebugEvent(wire));
            internal void Time(GameEngine game, int seconds, string date = null, string session = null) =>
                Inject(game, Wire(EventType.ACTIVITY_CHECKPOINT, new JObject { ["activeSeconds"] = seconds }, date, session));
            internal void Region(GameEngine game, int x, string date = null) =>
                Inject(game, Wire(EventType.REGION_DISCOVERED, new JObject { ["regionId"] = "grid-v1:" + x + ":1" }, date));
            internal void Capture(GameEngine game, string essence, string status = "UNIQUE", string date = null, string tag = null) =>
                Inject(game, Wire(EventType.DISCOVERY_CONFIRMED, CapturePayload(essence, status, Id(sequence + 5000), tag), date));

            internal string Command(GameEngine game, string type, JObject args, string expected = "PENDING")
            {
                string id = Guid.NewGuid().ToString("D");
                var command = new GameCommand(id, type, game.Snapshot().Value<long>("revision"), args);
                var result = game.Submit(command);
                if (expected == "PENDING") Await(game, result);
                else Expect(result.Code == expected, type + ": expected " + expected + ", got " + result.Code);
                return id;
            }
        }

        private sealed class VisualPort : IWorldRules
        {
            internal bool Visible = true;
            internal string Outcome = "OK";
            public bool HasVisual(string assetId) => Visible;
            public string Validate(GameCommand command, JObject candidateWorld) => Outcome;
        }

        private sealed class QueueProbe : IRealityProvider
        {
            internal readonly List<JObject> Pending = new List<JObject>();
            internal int AckAttempts;
            private readonly string save;
            internal QueueProbe(string directory) => save = Path.Combine(directory, "game-v1.normal.json");

            public BridgeReply Request(string operation, JObject args = null)
            {
                if (operation == "readPendingEvents")
                    return new BridgeReply("OK", data: new JObject { ["events"] = new JArray(Pending.Select(item => item.DeepClone())) });
                if (operation != "ackEvents") return new BridgeReply("UNKNOWN_OPERATION");
                AckAttempts++;
                var committedIds = RealityEvent.ReadJson(File.ReadAllText(save))["processedEventIds"];
                var ids = args["ids"].Values<string>().ToArray();
                Expect(ids.All(id => committedIds[id] != null), "ACK requires durable IDs");
                if (AckAttempts == 1) return new BridgeReply("BUSY");
                Pending.RemoveAll(item => ids.Contains(item.Value<string>("eventId")));
                return new BridgeReply("OK");
            }
        }
    }
}
#endif
