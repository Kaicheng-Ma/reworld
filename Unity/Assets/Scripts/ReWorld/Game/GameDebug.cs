#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json.Linq;
using ReWorld.Bridge;
using ReWorld.Contracts;

namespace ReWorld.Game
{
    public sealed partial class GameEngine
    {
        /// <summary>Callers enter this explicit mode from a developer-only surface.</summary>
        public static GameEngine OpenDebug(GameCatalog catalog, string directory, DebugRealityProvider provider = null,
            Func<bool> simulateSaveFailure = null) =>
            new GameEngine(catalog, directory, RealityMode.DEBUG, provider, simulateSaveFailure);

#if UNITY_EDITOR
        internal static GameEngine OpenVerification(GameCatalog catalog, string directory, IRealityProvider provider,
            Func<bool> simulateSaveFailure = null) =>
            new GameEngine(catalog, directory, RealityMode.NORMAL, provider, simulateSaveFailure);
#endif

        public CommandResult SetDebugResources(long vitality, long land, Essence? essence = null, long material = 0)
        {
            if (vitality < 0 || land < 0 || material < 0 || (essence.HasValue && !Enum.IsDefined(typeof(Essence), essence.Value)))
                return Result("INVALID_FIELD");
            return EditDebug(draft =>
            {
                draft.balance.vitality = vitality;
                draft.balance.land = land;
                foreach (Essence value in Enum.GetValues(typeof(Essence)))
                    if (essence == null || value == essence.Value) draft.balance.essence[value.ToString()] = material;
                return "OK";
            });
        }

        /// <summary>Save all edited resource values atomically in the DEBUG store.</summary>
        public CommandResult SetDebugBalances(long vitality, long land, IReadOnlyDictionary<Essence, long> materials)
        {
            if (vitality < 0 || land < 0 || materials == null) return Result("INVALID_FIELD");
            var keys = (Essence[])Enum.GetValues(typeof(Essence));
            foreach (Essence key in keys)
                if (!materials.TryGetValue(key, out long amount) || amount < 0)
                    return Result("INVALID_FIELD");

            return EditDebug(draft =>
            {
                draft.balance.vitality = vitality;
                draft.balance.land = land;
                foreach (Essence key in keys) draft.balance.essence[key.ToString()] = materials[key];
                return "OK";
            });
        }

        public CommandResult UnlockDebugBlueprint(string id = null) => EditDebug(draft =>
        {
            if (id == null) draft.unlockedBlueprintIds.UnionWith(catalog.Blueprints.Keys);
            else if (catalog.Blueprints.ContainsKey(id)) draft.unlockedBlueprintIds.Add(id);
            else return "INVALID_FIELD";
            return "OK";
        });

        public CommandResult SetDebugDate(string date)
        {
            if (date != null && !DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out _)) return Result("INVALID_FIELD");
            return EditDebug(draft =>
            {
                draft.debugDate = date;
                if (date != null) rules.Unlock(draft, GameCatalog.ParseDate(date));
                return "OK";
            });
        }

        public CommandResult InjectDebugEvent(JObject wire)
        {
            RealityEvent item;
            try { item = RealityEvent.Parse(wire); }
            catch (ContractException) { return Result("INVALID_EVENT"); }
            return EditDebug(draft => rules.Apply(draft, item));
        }

        /// <summary>Model the walk lifecycle using the same event reducer and DEBUG save transaction.</summary>
        public CommandResult SetDebugWalkState(SessionStatus next)
        {
            return EditDebug(draft =>
            {
                var previous = draft.debugWalk?.state ?? SessionStatus.IDLE;
                var transition = (previous, next) switch
                {
                    (SessionStatus.IDLE or SessionStatus.ENDED, SessionStatus.ACTIVE) => EventType.SESSION_STARTED,
                    (SessionStatus.ACTIVE, SessionStatus.PAUSED) => EventType.SESSION_PAUSED,
                    (SessionStatus.PAUSED, SessionStatus.ACTIVE) => EventType.SESSION_RESUMED,
                    (SessionStatus.ACTIVE or SessionStatus.PAUSED, SessionStatus.ENDED) => EventType.SESSION_ENDED,
                    _ => (EventType?)null
                };
                if (!transition.HasValue) return "INVALID_STATE";
                var payload = new JObject();
                if (transition == EventType.SESSION_STARTED)
                {
                    draft.debugWalk = new DebugWalk { id = Guid.NewGuid().ToString("D") };
                    payload["verificationStatus"] = "USER_CONFIRMED";
                }
                draft.debugWalk.state = next;
                return ApplyDebugWalkEvent(draft, transition.Value, payload);
            });
        }

        public CommandResult AddDebugWalkTime(int seconds) => EditDebug(draft =>
        {
            if (draft.debugWalk?.state != SessionStatus.ACTIVE) return "INVALID_STATE";
            if (seconds <= 0) return "INVALID_FIELD";
            var day = draft.dailyTasks.GetValueOrDefault(GameDate);
            int already = day?.secondsBySession.GetValueOrDefault(draft.debugWalk.id) ?? 0;
            if (seconds > int.MaxValue - already) return "INVALID_FIELD";
            draft.debugWalk.activeSeconds += seconds;
            return ApplyDebugWalkEvent(draft, EventType.ACTIVITY_CHECKPOINT,
                new JObject { ["activeSeconds"] = already + seconds });
        });

        public CommandResult VisitDebugCell() => EditDebug(draft =>
        {
            if (draft.debugWalk?.state != SessionStatus.ACTIVE) return "INVALID_STATE";
            // Use adjacent sample cells from the isolated history, never a device location.
            int index = draft.lifetime.regions.Count;
            string region;
            do { region = FormattableString.Invariant($"grid-v1:{index % 32}:{index++ / 32}"); }
            while (draft.lifetime.regions.Contains(region));
            draft.debugWalk.currentRegionId = region;
            draft.debugWalk.newRegions++;
            return ApplyDebugWalkEvent(draft, EventType.REGION_DISCOVERED, new JObject { ["regionId"] = region });
        });

        public CommandResult SimulateDebugDiscovery(Essence essence, DuplicateStatus duplicate) => EditDebug(draft =>
        {
            if (draft.debugWalk?.state != SessionStatus.ACTIVE) return "INVALID_STATE";
            if (!Enum.IsDefined(typeof(Essence), essence) || !Enum.IsDefined(typeof(DuplicateStatus), duplicate))
                return "INVALID_FIELD";
            var captureId = Guid.NewGuid().ToString("D");
            var payload = new JObject
            {
                ["captureId"] = captureId, ["primaryEssence"] = essence.ToString(),
                ["duplicateStatus"] = duplicate.ToString(), ["classificationScore"] = .80,
                ["contextTags"] = new JArray(), ["photoRef"] = "private/discoveries/debug.jpg"
            };
            string result = ApplyDebugWalkEvent(draft, EventType.DISCOVERY_CONFIRMED, payload);
            if (result == "OK")
            {
                var reward = draft.captureRewards[captureId];
                draft.debugWalk.lastDiscovery = FormattableString.Invariant(
                    $"Simulated {essence}: +{reward.amount} Essence, +{reward.land} Land");
            }
            return result;
        });

        public CommandResult SimulateDebugDiscoveryFailure() => EditDebug(draft =>
        {
            if (draft.debugWalk?.state != SessionStatus.ACTIVE) return "INVALID_STATE";
            // A failed classification has no discovery event and cannot reach the reward reducer.
            draft.debugWalk.lastDiscovery = "Simulated result: No eligible element";
            return "OK";
        });

        private string ApplyDebugWalkEvent(GameState draft, EventType type, JObject payload)
        {
            string date = GameDate;
            var wire = new JObject
            {
                ["schemaVersion"] = 1, ["mode"] = "DEBUG", ["sequence"] = checked(draft.lastEventSequence + 1),
                ["eventId"] = Guid.NewGuid().ToString("D"), ["eventType"] = type.ToString(),
                ["sessionId"] = draft.debugWalk.id, ["gameDate"] = date,
                ["occurredAtUtc"] = date + "T12:00:00Z", ["payload"] = payload
            };
            return rules.Apply(draft, RealityEvent.Parse(wire));
        }

        /// <summary>Seeds the standalone builder once and adds only missing starter tiles to existing saves.</summary>
        public CommandResult PrepareStandaloneBuilder(int minimumSize)
        {
            if (minimumSize < 1 || minimumSize > catalog.MaxIslandSize) return Result("INVALID_FIELD");
            return EditDebug(draft =>
            {
                bool changed = draft.revision == 0;
                if (changed)
                {
                    draft.balance.vitality = 240;
                    draft.balance.land = 32;
                    foreach (Essence material in Enum.GetValues(typeof(Essence)))
                        draft.balance.essence[material.ToString()] = 28;
                    draft.unlockedBlueprintIds.UnionWith(catalog.Blueprints.Keys);
                }
                for (int z = 0; z < minimumSize; z++)
                    for (int x = 0; x < minimumSize; x++)
                        changed |= draft.world.tiles.TryAdd(WorldState.Key(x, z), Terrain.GRASS);

                return changed ? "OK" : "NO_CHANGE";
            });
        }

        public CommandResult ResetDebug()
        {
            CheckOwner();
            if (Mode != RealityMode.DEBUG) return Result("MODE_MISMATCH");
            if (pending != null || acknowledgements != null) return Result("BUSY");
            if (provider != null) return Result("RESET_REQUIRES_ISOLATED_DEBUG_SOURCE");
            Begin(GameState.Create(catalog, Mode, committed.zoneId), null, null);
            return Result("PENDING");
        }

        private CommandResult EditDebug(Func<GameState, string> change)
        {
            CheckOwner();
            if (Mode != RealityMode.DEBUG) return Result("MODE_MISMATCH");
            if (pending != null) return Result("BUSY");
            if (saveStatus == "RECOVERY_REQUIRED") return Result(saveStatus);
            var draft = committed.Copy();
            string result = change(draft);
            if (result != "OK") return Result(result);
            // Developer-entered balances may be at the numeric limit when a reward is applied.
            if (!draft.balance.HasNonNegativeAmounts())
                return Result("BALANCE_OVERFLOW", "Lower the DEBUG balance before adding this reward.");
            Begin(draft, null, null);
            return Result("PENDING");
        }
    }
}
#endif
