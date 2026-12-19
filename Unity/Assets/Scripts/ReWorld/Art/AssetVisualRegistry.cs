using System;
using UnityEngine;

namespace ReWorld.Art
{
    /// <summary>Read-only visual identities for WP07 placement and WP08 catalog views.</summary>
    public sealed class AssetVisualRegistry : ScriptableObject
    {
        [Serializable]
        public sealed class Entry
        {
            public string assetId;
            public GameObject prefab;
            public Sprite thumbnail;
            public Vector2Int footprint;
            public string pivot;
            public string effectId;
        }

        [Serializable]
        public sealed class Effect
        {
            public string effectId;
            public GameObject prefab;
            public Bounds activityBounds;
            public int instanceLimit;
        }

        [Serializable]
        public sealed class NamedPrefab
        {
            public string id;
            public GameObject prefab;
        }

        [Serializable]
        public sealed class Icon
        {
            public string id;
            public Sprite sprite;
        }

        public Entry[] assets = Array.Empty<Entry>();
        public Effect[] effects = Array.Empty<Effect>();
        public NamedPrefab[] terrain = Array.Empty<NamedPrefab>();
        public Icon[] icons = Array.Empty<Icon>();

        public Entry FindAsset(string id) => Array.Find(assets, item => item.assetId == id);
        public Effect FindEffect(string id) => Array.Find(effects, item => item.effectId == id);
        public GameObject FindTerrain(string id) => Array.Find(terrain, item => item.id == id)?.prefab;
        public Sprite FindIcon(string id) => Array.Find(icons, item => item.id == id)?.sprite;
    }
}
