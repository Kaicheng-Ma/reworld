using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using ReWorld.Art;
using ReWorld.Game;
using UnityEngine;

namespace ReWorld.World
{
    public sealed class HabitatRegion
    {
        public string Key => RuleId+":"+Anchor.Id;
        public readonly string RuleId, EffectId;
        public readonly PlacedAsset Anchor;
        public readonly int Radius;
        public readonly Bounds ActivityBounds;

        internal HabitatRegion(string rule,string effect,PlacedAsset anchor,int radius,int worldSize)
        {
            RuleId=rule; EffectId=effect; Anchor=anchor; Radius=radius;
            var low=new Vector3(Math.Max(0,anchor.Anchor.x-radius)-.5f,0,Math.Max(0,anchor.Anchor.y-radius)-.5f);
            var high=new Vector3(Math.Min(worldSize-1,anchor.Anchor.x+radius)+.5f,2.6f,Math.Min(worldSize-1,anchor.Anchor.y+radius)+.5f);
            ActivityBounds=new Bounds((low+high)*.5f,high-low);
        }
    }

    /// <summary>Queries Chebyshev neighborhoods with deterministic anchors and unique witness objects.</summary>
    public sealed class HabitatRules
    {
        private sealed class Rule
        {
            public string id,anchor,effect;
            public int radius,limit;
            public string[] slots;
        }

        private readonly Rule[] rules;
        private readonly Dictionary<string,HashSet<string>> tags;
        private readonly int worldSize, animalLimit, visualLimit;

        public HabitatRules(GameCatalog catalog)
        {
            var document=catalog.DescribeHabitatRules();
            worldSize=catalog.MaxIslandSize;
            animalLimit=document.Value<int>("maxAnimals");
            visualLimit=document.Value<int>("maxParticles");
            tags=catalog.AssetIds.ToDictionary(id=>id,
                id=>new HashSet<string>(catalog.DescribeAsset(id)["tags"].Values<string>(),StringComparer.Ordinal));
            rules=document["rules"].OfType<JObject>().Select(rule=>new Rule
            {
                id=rule.Value<string>("id"),anchor=rule.Value<string>("anchorTag"),
                effect=rule.Value<string>("effectId"),radius=rule.Value<int>("radiusTiles"),limit=rule.Value<int>("maxInstances"),
                slots=((JObject)rule["requiredTags"]).Properties()
                    .SelectMany(tag=>Enumerable.Repeat(tag.Name,tag.Value.Value<int>())).ToArray()
            }).ToArray();
        }

        private bool HasTag(PlacedAsset asset,string tag) =>
            tags.TryGetValue(asset.AssetId,out var set) && set.Contains(tag);

        public IReadOnlyList<HabitatRegion> Qualified(WorldLayout layout)
        {
            var placements=layout.Placements.Values.OrderBy(placed=>placed.Anchor.y).ThenBy(placed=>placed.Anchor.x)
                .ThenBy(placed=>placed.Id,StringComparer.Ordinal).ToArray();
            var regions=new List<HabitatRegion>();
            foreach(var rule in rules)
                foreach(var anchor in placements.Where(placed=>HasTag(placed,rule.anchor)))
                {
                    var nearby=placements.Where(placed=>placed.Id!=anchor.Id &&
                        Distance(placed.Anchor,anchor.Anchor)<=rule.radius).ToArray();
                    if(Matches(rule,anchor,nearby))
                        regions.Add(new HabitatRegion(rule.id,rule.effect,anchor,rule.radius,worldSize));
                }
            return regions.AsReadOnly();
        }

        private bool Matches(Rule rule,PlacedAsset anchor,PlacedAsset[] neighbors)
        {
            var slots=rule.slots.ToList();
            // The anchor participates once. Reserve its anchor-tag slot when the rule names it.
            int anchorSlot=slots.IndexOf(rule.anchor);
            if(anchorSlot>=0) slots.RemoveAt(anchorSlot);
            else neighbors=new[]{anchor}.Concat(neighbors).ToArray();

            // Match tag slots to objects. An object bearing multiple tags cannot satisfy two slots.
            var owner=Enumerable.Repeat(-1,neighbors.Length).ToArray();
            bool Match(int slot,bool[] visited)
            {
                for(int i=0;i<neighbors.Length;i++)
                {
                    if(visited[i] || !HasTag(neighbors[i],slots[slot])) continue;
                    visited[i]=true;
                    if(owner[i]>=0 && !Match(owner[i],visited)) continue;
                    owner[i]=slot;
                    return true;
                }
                return false;
            }
            return Enumerable.Range(0,slots.Count).All(slot=>Match(slot,new bool[neighbors.Length]));
        }

        public IReadOnlyList<HabitatRegion> Visible(IReadOnlyList<HabitatRegion> qualified,AssetVisualRegistry registry)
        {
            var output=new List<HabitatRegion>();
            int animalCount=0, visualCount=0;
            foreach(var rule in rules)
            {
                var effect=registry.FindEffect(rule.effect);
                if(effect?.prefab==null) continue;
                int count=0;
                int parts=effect.prefab.GetComponent<LocalArtMotion>()?.pieces?.Length ?? 1;
                bool animal=rule.effect=="BUTTERFLY" || rule.effect=="BIRD" || rule.effect=="FISH";
                foreach(var region in qualified.Where(region=>region.RuleId==rule.id))
                {
                    if(count>=Math.Min(rule.limit,effect.instanceLimit)) break;
                    if(output.Any(prev=>prev.EffectId==region.EffectId && Intersects(prev.ActivityBounds,region.ActivityBounds))) continue;
                    if(animal ? animalCount+parts>animalLimit : visualCount+parts>visualLimit) continue;
                    if(animal) animalCount+=parts; else visualCount+=parts;
                    count++;
                    output.Add(region);
                }
            }
            return output.AsReadOnly();
        }

        private static int Distance(Vector2Int a,Vector2Int b) =>
            Math.Max(Math.Abs(a.x-b.x),Math.Abs(a.y-b.y));

        private static bool Intersects(Bounds a,Bounds b) =>
            a.min.x<b.max.x && a.max.x>b.min.x && a.min.z<b.max.z && a.max.z>b.min.z;
    }

    /// <summary>WP05 calls this port with its own candidate; preview and commit share its validation.</summary>
    public sealed class SandboxWorldPort : IWorldRules,IWorldAchievements
    {
        private readonly AssetVisualRegistry registry;
        public HabitatRules Habitats { get; }
        public SandboxWorldPort(GameCatalog catalog,AssetVisualRegistry registry)
        {
            this.registry=registry;
            Habitats=new HabitatRules(catalog);
        }

        public bool HasVisual(string assetId) => registry.FindAsset(assetId)?.prefab!=null;

        public string Validate(GameCommand command,JObject candidateWorld)
        {
            var world=WorldLayout.From(candidateWorld);
            if(command.Type=="RECORD_HABITAT" && !Habitats.Qualified(world)
                .Any(region=>region.RuleId==command.Payload.Value<string>("ruleId")))
                return "HABITAT_INACTIVE";
            return "OK";
        }

        public IEnumerable<string> ActiveHabitatIds(JObject candidateWorld) =>
            Habitats.Qualified(WorldLayout.From(candidateWorld)).Select(region=>region.RuleId).Distinct();
    }
}
