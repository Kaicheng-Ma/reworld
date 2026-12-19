using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using ReWorld.Contracts;

namespace ReWorld.Game
{
    /// <summary>Deterministic rewards and permanent blueprint qualification.</summary>
    internal sealed class GameRules
    {
        private readonly GameCatalog catalog;
        internal GameRules(GameCatalog catalog) => this.catalog = catalog;

        internal string Apply(GameState state, RealityEvent item)
        {
            if (item.Mode != state.mode) return "MODE_MISMATCH";
            if (state.processedEventIds.TryGetValue(item.EventId, out long stored))
                return stored == item.Sequence ? "REPLAY" : "INVALID_SEQUENCE";
            if (item.Sequence <= state.lastEventSequence ||
                (state.mode == RealityMode.NORMAL && item.Sequence - state.lastEventSequence != 1L))
                return "SEQUENCE_GAP";

            if (item.Type == EventType.ACTIVITY_CHECKPOINT || item.Type == EventType.REGION_DISCOVERED ||
                item.Type == EventType.DISCOVERY_CONFIRMED)
            {
                var date = GameCatalog.ParseDate(item.GameDate);
                if (!state.dailyTasks.TryGetValue(item.GameDate, out var daily))
                    state.dailyTasks[item.GameDate] = daily = new DailyProgress();
                long initialVitality = state.balance.vitality;
                var oldBlueprints = new HashSet<string>(state.unlockedBlueprintIds);
                if (!state.sessionRewards.TryGetValue(item.SessionId, out var earnings))
                    state.sessionRewards[item.SessionId] = earnings = new SessionRewards();
                switch (item.Type)
                {
                    case EventType.ACTIVITY_CHECKPOINT:
                        var seconds = item.Payload.Value<int>("activeSeconds");
                        daily.secondsBySession[item.SessionId] =
                            Math.Max(seconds, daily.secondsBySession.GetValueOrDefault(item.SessionId));
                        if (daily.ActiveSeconds >= catalog.EffectiveDaySeconds)
                            foreach (var progress in Evidence(state, date)) progress.activeDays.Add(item.GameDate);
                        break;
                    case EventType.REGION_DISCOVERED:
                        string region = item.Payload.Value<string>("regionId");
                        if (!state.lifetime.regions.Contains(region))
                        {
                            daily.newRegions++;
                            foreach (var progress in Evidence(state, date)) progress.regions.Add(region);
                        }
                        break;
                    case EventType.DISCOVERY_CONFIRMED:
                        ApplyCapture(state, item, daily, date, earnings);
                        break;
                }

                AwardDailyTasks(state, daily);
                Unlock(state, date);
                earnings.vitality += state.balance.vitality - initialVitality;
                earnings.blueprints.UnionWith(state.unlockedBlueprintIds.Except(oldBlueprints));
            }

            state.processedEventIds.Add(item.EventId, item.Sequence);
            state.lastEventSequence = item.Sequence;
            return "OK";
        }

        private void ApplyCapture(GameState state, RealityEvent item, DailyProgress day, DateTime date, SessionRewards earnings)
        {
            var payload = item.Payload;
            string status = payload.Value<string>("duplicateStatus");
            string captureId = payload.Value<string>("captureId");
            if (!state.captureIds.Add(captureId)) return;
            string essence = payload.Value<string>("primaryEssence");
            var reward = new CaptureReward { essence = essence, duplicateStatus = status };
            state.captureRewards.Add(captureId, reward);
            if (status == "EXACT") return;
            earnings.discoveries++;
            var tier = catalog.Tier(day.rewardedCaptures + 1);
            if (tier != null)
            {
                day.rewardedCaptures++;
                reward.amount = tier.Value<int>(status == "UNIQUE" ? "uniqueEssence" : "suspectedEssence");
                reward.land = tier.Value<int>("land");
                state.balance.essence[essence] += reward.amount;
                state.balance.land += reward.land;
                earnings.land += reward.land;
                earnings.essence[essence] = earnings.essence.GetValueOrDefault(essence) + reward.amount;
            }

            if (status != "UNIQUE") return;
            day.uniqueDiscoveries++;
            var tags = payload["contextTags"].Values<string>();
            foreach (var progress in Evidence(state, date)) progress.RecordDiscovery(essence, tags);
        }

        private void AwardDailyTasks(GameState state, DailyProgress day)
        {
            foreach (JObject task in catalog.Tasks)
            {
                long value = task.Value<string>("metric") switch
                {
                    "ACTIVE_SECONDS" => day.ActiveSeconds,
                    "UNIQUE_DISCOVERIES" => day.uniqueDiscoveries,
                    "NEW_REGIONS" => day.newRegions,
                    _ => throw new FormatException("Unknown daily task metric.")
                };
                if (value >= task.Value<int>("threshold") && day.completed.Add(task.Value<string>("id")))
                    state.balance.vitality += task.Value<int>("vitality");
            }
        }

        // Windows retain their own evidence between years. Event dates select evidence, even for delayed input.
        private IEnumerable<Progress> Evidence(GameState state, DateTime date)
        {
            yield return state.lifetime;
            foreach (string window in catalog.Windows.Keys)
            {
                if (!catalog.IsInWindow(window, date)) continue;
                if (!state.seasonal.TryGetValue(window, out var progress))
                    state.seasonal.Add(window, progress = new Progress());
                yield return progress;
            }
        }

        internal void Unlock(GameState state, DateTime date)
        {
            bool changed;
            do
            {
                changed = false;
                foreach (var entry in catalog.Blueprints)
                {
                    if (state.unlockedBlueprintIds.Contains(entry.Key)) continue;
                    if (Missing(state, (JObject)entry.Value["condition"], date).Count == 0)
                        changed |= state.unlockedBlueprintIds.Add(entry.Key);
                }
            } while (changed);
        }

        internal JObject DescribeBlueprint(GameState state, string assetId, DateTime date, bool visualReady)
        {
            if (assetId == null || !catalog.Assets.TryGetValue(assetId, out var asset)) return null;
            string blueprintId = asset.Value<string>("blueprintId");
            bool unlocked = state.unlockedBlueprintIds.Contains(blueprintId);
            var requirement = (JObject)catalog.Blueprints[blueprintId]["condition"];
            var resources = WorldRules.MissingResources(state.balance, asset["cost"]);
            string status = !unlocked ? "LOCKED" : resources.Count > 0 ? "NEEDS_RESOURCES" :
                visualReady ? "BUILDABLE" : "NOT_AVAILABLE";
            return new JObject
            {
                ["asset"] = asset.DeepClone(), ["status"] = status, ["unlocked"] = unlocked,
                ["missingRequirements"] = unlocked ? new JArray() : Missing(state, requirement, date),
                ["missingResources"] = resources,
                ["pinned"] = state.pinnedBlueprintIds.Contains(blueprintId)
            };
        }

        private JArray Missing(GameState state, JObject condition, DateTime date)
        {
            var missing = new JArray();
            void Need(string type, string key, int required, int have)
            {
                if (have < required)
                    missing.Add(new JObject { ["type"] = type, ["key"] = key, ["required"] = required, ["have"] = have });
            }

            string window = condition.Value<string>("window");
            Progress progress = state.lifetime;
            if (window != null)
            {
                Need("WINDOW", window, 1, catalog.IsInWindow(window, date) ? 1 : 0);
                progress = state.seasonal.GetValueOrDefault(window) ?? new Progress();
            }

            if (condition["discoveries"] is JObject discoveries)
                foreach (var requirement in discoveries.Properties())
                    Need("DISCOVERY", requirement.Name, requirement.Value.Value<int>(), progress.discoveries.GetValueOrDefault(requirement.Name));

            if (condition["anyDiscoveries"] is JObject alternatives &&
                !alternatives.Properties().Any(alternative => progress.discoveries.GetValueOrDefault(alternative.Name) >= alternative.Value.Value<int>()))
            {
                missing.Add(new JObject
                {
                    ["type"] = "ANY_DISCOVERY",
                    ["choices"] = new JArray(alternatives.Properties().Select(choice => new JObject
                    {
                        ["key"] = choice.Name, ["required"] = choice.Value.Value<int>(),
                        ["have"] = progress.discoveries.GetValueOrDefault(choice.Name)
                    }))
                });
            }

            Need("TOTAL_DISCOVERIES", null, condition.Value<int?>("totalDiscoveries") ?? 0, progress.TotalDiscoveries);
            Need("REGIONS", null, condition.Value<int?>("regions") ?? 0, progress.regions.Count);
            Need("ACTIVE_DAYS", null, condition.Value<int?>("activeDays") ?? 0, progress.activeDays.Count);
            Need("HABITATS", null, condition.Value<int?>("habitatsActivated") ?? 0, state.habitatAchievements.Count);
            if (condition["contextDiscoveries"] is JArray contexts)
                foreach (JObject item in contexts)
                {
                    string essence = item.Value<string>("essence");
                    string tag = item.Value<string>("tag");
                    int seen = progress.context.GetValueOrDefault(essence)?.GetValueOrDefault(tag) ?? 0;
                    Need("CONTEXT_DISCOVERY", $"{essence}:{tag}", item.Value<int>("count"), seen);
                }

            if (condition["requiresBlueprints"] is JArray blueprints)
                foreach (string id in blueprints.Values<string>())
                    Need("BLUEPRINT", id, 1, state.unlockedBlueprintIds.Contains(id) ? 1 : 0);

            if (condition["requiresHabitats"] is JArray habitats)
                foreach (string id in habitats.Values<string>())
                    Need("HABITAT", id, 1, state.habitatAchievements.ContainsKey(id) ? 1 : 0);
            return missing;
        }
    }
}
