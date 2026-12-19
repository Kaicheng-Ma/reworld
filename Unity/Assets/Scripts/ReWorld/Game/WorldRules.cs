using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ReWorld.Contracts;

namespace ReWorld.Game
{
    public sealed class GameCommand
    {
        public string CommandId { get; }
        public string Type { get; }
        public long ExpectedRevision { get; }
        private readonly JObject payload;
        public JObject Payload => (JObject)payload.DeepClone();

        public GameCommand(string commandId, string type, long expectedRevision, JObject payload = null)
        {
            CommandId = commandId;
            Type = type;
            ExpectedRevision = expectedRevision;
            this.payload = payload == null ? new JObject() : (JObject)payload.DeepClone();
        }
    }

    /// <summary>WP07 supplies the registered visuals and validates spatial and habitat rules.</summary>
    public interface IWorldRules
    {
        bool HasVisual(string assetId);
        // Return OK to approve a read-only candidate world or an error code to leave the transaction untouched.
        string Validate(GameCommand command, JObject candidateWorld);
    }

    /// <summary>Supplies world-qualified habitat evidence to the same save transaction as a placement.</summary>
    public interface IWorldAchievements
    {
        IEnumerable<string> ActiveHabitatIds(JObject candidateWorld);
    }

    /// <summary>Owns the game's land, costs, inventory, and the atomic transaction boundary.</summary>
    internal sealed class WorldRules
    {
        private readonly GameCatalog catalog;
        internal WorldRules(GameCatalog catalog) => this.catalog = catalog;

        internal string Apply(GameState state, GameCommand command, IWorldRules port, string date)
        {
            var args = command.Payload;
            if (command.Type == "CANCEL") return "NO_CHANGE";
            if (command.Type == "PIN" || command.Type == "UNPIN")
            {
                string id = Text(args, "blueprintId");
                if (id == null || !catalog.Blueprints.ContainsKey(id)) return "INVALID_FIELD";
                if (command.Type == "UNPIN") return state.pinnedBlueprintIds.Remove(id) ? "OK" : "NO_CHANGE";
                if (state.pinnedBlueprintIds.Contains(id)) return "NO_CHANGE";
                if (state.pinnedBlueprintIds.Count >= catalog.MaxPinned) return "PIN_LIMIT";
                state.pinnedBlueprintIds.Add(id);
                return "OK";
            }

            if (port == null) return "WORLD_UNAVAILABLE";
            string outcome = command.Type switch
            {
                "BUILD" => Place(state, command.CommandId, args, port, false),
                "REDEPLOY" => Place(state, command.CommandId, args, port, true),
                "MOVE" or "ROTATE" => Move(state, args, command.Type == "ROTATE"),
                "REMOVE" => Remove(state, args),
                "EXPAND" => ChangeTile(state, args, true),
                "TERRAFORM" => ChangeTile(state, args, false),
                "RECORD_HABITAT" => RecordHabitat(state, args, date),
                _ => "UNKNOWN_COMMAND"
            };
            // State is a draft. Any veto rolls back both the world mutation and its resource changes.
            if (outcome != "OK") return outcome;
            var candidate = JObject.FromObject(state.world, JsonSerializer.Create(GameState.Wire));
            string validated = port.Validate(command, candidate) ?? "WORLD_INVALID";
            if (validated == "OK" && port is IWorldAchievements achievements)
                foreach (string id in achievements.ActiveHabitatIds(candidate))
                    if (catalog.Habitats.Contains(id)) state.habitatAchievements.TryAdd(id, date);
            return validated;
        }

        private string Place(GameState state, string id, JObject args, IWorldRules port, bool redeploy)
        {
            string assetId = Text(args, "assetId");
            if (assetId == null || !catalog.Assets.TryGetValue(assetId, out var asset)) return "INVALID_FIELD";
            if (!state.unlockedBlueprintIds.Contains(asset.Value<string>("blueprintId"))) return "BLUEPRINT_LOCKED";
            if (!port.HasVisual(assetId)) return "ASSET_UNAVAILABLE";
            if (state.world.placements.ContainsKey(id) || !Number(args, "x", out int x) ||
                !Number(args, "z", out int z) || !Rotation(args, out int turns)) return "INVALID_FIELD";

            var candidate = new Placement { assetId = assetId, x = x, z = z, quarterTurns = turns };
            string valid = CheckPlacement(state.world, id, candidate);
            if (valid != "OK") return valid;
            if (redeploy)
            {
                int count = state.inventory.GetValueOrDefault(assetId);
                if (count <= 0) return "NO_INVENTORY";
                if (count == 1) state.inventory.Remove(assetId);
                else state.inventory[assetId] = count - 1;
            }
            else
            {
                var cost = asset["cost"];
                if (MissingResources(state.balance, cost).Count > 0) return "INSUFFICIENT_RESOURCES";
                state.balance.vitality -= cost.Value<long?>("vitality") ?? 0L;
                state.balance.land -= cost.Value<long?>("land") ?? 0L;
                if (cost["essence"] is JObject materials)
                    foreach (JProperty material in materials.Properties())
                        state.balance.essence[material.Name] -= material.Value.Value<long>();
            }
            state.world.placements.Add(id, candidate);
            return "OK";
        }

        private string Move(GameState state, JObject args, bool rotate)
        {
            string id = Text(args, "placementId");
            if (id == null || !state.world.placements.TryGetValue(id, out var existing)) return "NOT_FOUND";
            int x = existing.x, z = existing.z, turns = existing.quarterTurns;
            if (rotate ? !Number(args, "quarterTurns", out turns) || turns < 0 || turns > 3 :
                !Number(args, "x", out x) || !Number(args, "z", out z))
                return "INVALID_FIELD";
            if (x == existing.x && z == existing.z && turns == existing.quarterTurns) return "NO_CHANGE";

            var moved = new Placement { assetId = existing.assetId, x = x, z = z, quarterTurns = turns };
            string valid = CheckPlacement(state.world, id, moved);
            if (valid == "OK") state.world.placements[id] = moved;
            return valid;
        }

        private static string Remove(GameState state, JObject args)
        {
            string id = Text(args, "placementId");
            if (id == null || !state.world.placements.TryGetValue(id, out var old)) return "NOT_FOUND";
            state.world.placements.Remove(id);
            state.inventory[old.assetId] = state.inventory.GetValueOrDefault(old.assetId) + 1;
            return "OK";
        }

        private string ChangeTile(GameState state, JObject args, bool expand)
        {
            if (!Number(args, "x", out int x) || !Number(args, "z", out int z)) return "INVALID_FIELD";
            if (!Inside(x, z)) return "OUT_OF_BOUNDS";
            string key = WorldState.Key(x, z);
            bool exists = state.world.tiles.TryGetValue(key, out Terrain previous);
            var terrain = Terrain.GRASS;
            if (expand)
            {
                if (exists) return "NO_CHANGE";
                bool adjacent = state.world.tiles.ContainsKey(WorldState.Key(x - 1, z)) ||
                    state.world.tiles.ContainsKey(WorldState.Key(x + 1, z)) ||
                    state.world.tiles.ContainsKey(WorldState.Key(x, z - 1)) ||
                    state.world.tiles.ContainsKey(WorldState.Key(x, z + 1));
                if (!adjacent) return "NO_ADJACENT_LAND";
            }
            else
            {
                if (!exists) return "LAND_LOCKED";
                if (!Enum.TryParse(Text(args, "terrain"), false, out terrain) || terrain.ToString() != Text(args, "terrain"))
                    return "INVALID_FIELD";
                if (terrain == previous) return "NO_CHANGE";
                if (state.world.placements.Values.Any(placement => Cells(placement).Contains((x, z))))
                    return "OCCUPIED";
            }

            int cost = expand ? catalog.Economy.Value<int>("expandLandCost") :
                catalog.Economy["terrainLandCost"].Value<int>(terrain.ToString());
            if (state.balance.land < cost) return "INSUFFICIENT_RESOURCES";
            state.balance.land -= cost;
            state.world.tiles[key] = terrain;
            return "OK";
        }

        private string RecordHabitat(GameState state, JObject args, string date)
        {
            string ruleId = Text(args, "ruleId");
            if (ruleId == null || !catalog.Habitats.Contains(ruleId)) return "INVALID_FIELD";
            return state.habitatAchievements.TryAdd(ruleId, date) ? "OK" : "NO_CHANGE";
        }

        private string CheckPlacement(WorldState world, string id, Placement candidate)
        {
            if (!Inside(candidate.x, candidate.z)) return "OUT_OF_BOUNDS";
            var occupied = new HashSet<(int, int)>(world.placements.Where(pair => pair.Key != id)
                .SelectMany(pair => Cells(pair.Value)));
            var supported = catalog.Assets[candidate.assetId]["compatibleTerrain"].Values<string>();
            foreach (var (x, z) in Cells(candidate))
            {
                if (!Inside(x, z)) return "OUT_OF_BOUNDS";
                if (!world.tiles.TryGetValue(WorldState.Key(x, z), out var terrain)) return "LAND_LOCKED";
                if (occupied.Contains((x, z))) return "OCCUPIED";
                if (!supported.Contains(terrain.ToString())) return "INCOMPATIBLE_TERRAIN";
            }
            return "OK";
        }

        private IEnumerable<(int, int)> Cells(Placement placement)
        {
            var footprint = catalog.Assets[placement.assetId]["footprint"];
            int width = footprint.Value<int>("width"), depth = footprint.Value<int>("depth");
            if (placement.quarterTurns % 2 != 0) (width, depth) = (depth, width);
            for (int x = placement.x; x < placement.x + width; x++)
                for (int z = placement.z; z < placement.z + depth; z++)
                    yield return (x, z);
        }

        private bool Inside(int x, int z)
        {
            int size = catalog.Economy.Value<int>("maxIslandSize");
            return x >= 0 && z >= 0 && x < size && z < size;
        }

        internal static JArray MissingResources(Balance balance, JToken cost)
        {
            var missing = new JArray();
            void Check(string key, long required, long have)
            {
                if (have < required) missing.Add(new JObject { ["key"] = key, ["required"] = required, ["have"] = have });
            }
            Check("VITALITY", cost.Value<long?>("vitality") ?? 0L, balance.vitality);
            Check("LAND", cost.Value<long?>("land") ?? 0L, balance.land);
            if (cost["essence"] is JObject essence)
                foreach (JProperty item in essence.Properties())
                    Check(item.Name, item.Value.Value<long>(), balance.essence.GetValueOrDefault(item.Name));
            return missing;
        }

        private static bool Rotation(JObject args, out int value)
        {
            if (args["quarterTurns"] != null) return Number(args, "quarterTurns", out value) && value >= 0 && value <= 3;
            value = 0;
            return true;
        }

        private static bool Number(JObject args, string key, out int value)
        {
            value = 0;
            return args[key]?.Type == JTokenType.Integer && int.TryParse(args[key].ToString(), out value);
        }

        private static string Text(JObject args, string key) =>
            args[key]?.Type == JTokenType.String ? args.Value<string>(key) : null;
    }
}
