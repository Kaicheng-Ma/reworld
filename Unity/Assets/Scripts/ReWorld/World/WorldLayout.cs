using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using ReWorld.Art;
using UnityEngine;

namespace ReWorld.World
{
    public readonly struct PlacedAsset : IEquatable<PlacedAsset>
    {
        public readonly string Id;
        public readonly string AssetId;
        public readonly Vector2Int Anchor;
        public readonly int Turns;
        public PlacedAsset(string id,string assetId,Vector2Int anchor,int turns)
        { Id=id; AssetId=assetId; Anchor=anchor; Turns=turns; }
        public bool Equals(PlacedAsset other) =>
            Id==other.Id && AssetId==other.AssetId && Anchor==other.Anchor && Turns==other.Turns;
    }

    /// <summary>Projects the committed JSON into display data. Unity x/z maps to the two integer grid axes.</summary>
    public sealed class WorldLayout
    {
        public IReadOnlyDictionary<Vector2Int,string> Tiles { get; }
        public IReadOnlyDictionary<string,PlacedAsset> Placements { get; }

        private WorldLayout(Dictionary<Vector2Int,string> tiles, Dictionary<string,PlacedAsset> placements)
        {
            Tiles=new System.Collections.ObjectModel.ReadOnlyDictionary<Vector2Int,string>(tiles);
            Placements=new System.Collections.ObjectModel.ReadOnlyDictionary<string,PlacedAsset>(placements);
        }

        public static WorldLayout From(JObject world)
        {
            var tiles=new Dictionary<Vector2Int,string>();
            var placed=new Dictionary<string,PlacedAsset>(StringComparer.Ordinal);
            foreach(var cell in ((JObject)world["tiles"]).Properties())
            {
                var pair=cell.Name.Split(':');
                if(pair.Length!=2) throw new FormatException("Invalid tile key.");
                tiles.Add(new Vector2Int(int.Parse(pair[0],CultureInfo.InvariantCulture),
                    int.Parse(pair[1],CultureInfo.InvariantCulture)),cell.Value.Value<string>());
            }
            foreach(var entry in ((JObject)world["placements"]).Properties())
                placed.Add(entry.Name,new PlacedAsset(entry.Name,entry.Value.Value<string>("assetId"),
                    new Vector2Int(entry.Value.Value<int>("x"),entry.Value.Value<int>("z")),entry.Value.Value<int>("quarterTurns")));
            return new WorldLayout(tiles,placed);
        }

        public string At(Vector2Int tile, AssetVisualRegistry registry)
        {
            foreach(var pair in Placements)
            {
                var asset=registry.FindAsset(pair.Value.AssetId);
                if(asset==null) continue;
                var local=tile-pair.Value.Anchor;
                var size=Size(asset.footprint,pair.Value.Turns);
                if(local.x>=0 && local.y>=0 && local.x<size.x && local.y<size.y) return pair.Key;
            }
            return null;
        }

        public static Vector2Int Size(Vector2Int size,int turns) =>
            (turns&1)==0 ? size : new Vector2Int(size.y,size.x);

        public static Vector3 Point(Vector2Int tile) => new Vector3(tile.x,0,tile.y);

        // WP05 always keeps the anchor at the minimum corner of the occupied rectangle.
        // A raw Unity yaw would swing a multi-tile mesh into negative coordinates.
        public static Vector3 VisualOrigin(Vector2Int tile,Vector2Int footprint,int turns)
        {
            var offset=turns switch
            {
                1 => new Vector2Int(0,footprint.x-1),
                2 => new Vector2Int(footprint.x-1,footprint.y-1),
                3 => new Vector2Int(footprint.y-1,0),
                _ => Vector2Int.zero
            };
            return Point(tile+offset);
        }

        public static Quaternion Yaw(int turns) => Quaternion.Euler(0,turns*90,0);

        public static IEnumerable<Vector2Int> Cells(PlacedAsset placed,Vector2Int footprint)
        {
            var size=Size(footprint,placed.Turns);
            for(int z=0;z<size.y;z++)
                for(int x=0;x<size.x;x++)
                    yield return placed.Anchor+new Vector2Int(x,z);
        }
    }
}
