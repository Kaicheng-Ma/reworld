using System;
using System.Collections.Generic;
using System.Linq;
using ReWorld.Art;
using UnityEngine;

namespace ReWorld.World
{
    public sealed class WorldView : MonoBehaviour
    {
        [SerializeField] private Shader overlayShader;
        private readonly Dictionary<Vector2Int,(string kind,GameObject visual)> tiles=new();
        private readonly Dictionary<string,(PlacedAsset placed,GameObject visual)> placements=new(StringComparer.Ordinal);
        private readonly Dictionary<string,(string effect,GameObject visual)> effects=new(StringComparer.Ordinal);
        private readonly Dictionary<string,Stack<GameObject>> pool=new(StringComparer.Ordinal);
        private Transform tileRoot,placementRoot,effectRoot,previewRoot;
        private Mesh marker;
        private Material good,bad;
        private AssetVisualRegistry art;

        public int LiveEffects => effects.Count;

        public void Configure(AssetVisualRegistry registry,Shader previewShader)
        {
            art=registry;
            overlayShader=previewShader;
            tileRoot=Group("Terrain");
            placementRoot=Group("Placements");
            effectRoot=Group("Habitats");
            previewRoot=Group("Placement preview");
            marker=new Mesh {name="Tile outline"};
            marker.vertices=new[]{new Vector3(-.46f,.013f,-.46f),new Vector3(-.46f,.013f,.46f),
                new Vector3(.46f,.013f,.46f),new Vector3(.46f,.013f,-.46f)};
            marker.triangles=new[]{0,1,2,0,2,3};
            marker.RecalculateBounds();
            good=new Material(overlayShader);
            bad=new Material(overlayShader);
            good.SetColor("_Tint",new Color(.29f,.72f,.48f,.48f));
            bad.SetColor("_Tint",new Color(.87f,.37f,.31f,.54f));
        }

        private Transform Group(string name)
        {
            var group=new GameObject(name).transform;
            group.SetParent(transform,false);
            return group;
        }

        /// <summary>Apply only the difference from a saved world. Stable objects keep the same transforms and instances.</summary>
        public void Sync(WorldLayout world,IReadOnlyList<HabitatRegion> active)
        {
            foreach(var key in tiles.Keys.Where(key=>!world.Tiles.ContainsKey(key)).ToArray())
            {
                Remove(tiles[key].visual);tiles.Remove(key);
            }
            foreach(var tile in world.Tiles)
            {
                if(tiles.TryGetValue(tile.Key,out var old) && old.kind==tile.Value) continue;
                var prefab=art.FindTerrain(tile.Value);
                if(prefab==null) throw new InvalidOperationException("Missing terrain visual "+tile.Value);
                var rendered=Instantiate(prefab,tileRoot);
                rendered.transform.localPosition=WorldLayout.Point(tile.Key);
                Remove(old.visual);
                tiles[tile.Key]=(tile.Value,rendered);
            }
            foreach(var key in placements.Keys.Where(key=>!world.Placements.ContainsKey(key)).ToArray())
            {
                Remove(placements[key].visual);placements.Remove(key);
            }
            foreach(var item in world.Placements.Values)
            {
                bool existed=placements.TryGetValue(item.Id,out var old);
                if(existed && old.placed.Equals(item)) continue;
                var model=art.FindAsset(item.AssetId);
                if(model?.prefab==null) throw new InvalidOperationException("Missing placeable visual "+item.AssetId);
                var rendered=existed && old.placed.AssetId==item.AssetId ? old.visual : Instantiate(model.prefab,placementRoot);
                rendered.name=item.AssetId+" ("+item.Id+")";
                rendered.transform.localPosition=WorldLayout.VisualOrigin(item.Anchor,model.footprint,item.Turns);
                rendered.transform.localRotation=WorldLayout.Yaw(item.Turns);
                if(existed && rendered!=old.visual) Remove(old.visual);
                placements[item.Id]=(item,rendered);
            }

            var IDs=new HashSet<string>(active.Select(region=>region.Key));
            foreach(var key in effects.Keys.Where(key=>!IDs.Contains(key)).ToArray())
            {
                var item=effects[key];
                item.visual.SetActive(false);
                pool[item.effect].Push(item.visual);
                effects.Remove(key);
            }
            foreach(var region in active)
            {
                var visual=art.FindEffect(region.EffectId);
                if(visual?.prefab==null) continue;
                if(!effects.TryGetValue(region.Key,out var current))
                {
                    if(!pool.TryGetValue(region.EffectId,out var available))
                        pool.Add(region.EffectId,available=new Stack<GameObject>());
                    GameObject instance=available.Count>0?available.Pop():Instantiate(visual.prefab,effectRoot);
                    current=(region.EffectId,instance);
                    effects.Add(region.Key,current);
                }

                var asset=art.FindAsset(region.Anchor.AssetId);
                var footprint=WorldLayout.Size(asset.footprint,region.Anchor.Turns);
                Vector3 center=WorldLayout.Point(region.Anchor.Anchor)+new Vector3((footprint.x-1)*.5f,
                    region.EffectId=="RIPPLE" ? (footprint.x>1?.247f:.124f) : 0,(footprint.y-1)*.5f);
                var room=region.ActivityBounds;
                var motion=visual.activityBounds.extents;
                center.x=Mathf.Clamp(center.x,room.min.x+motion.x,room.max.x-motion.x);
                center.z=Mathf.Clamp(center.z,room.min.z+motion.z,room.max.z-motion.z);
                current.visual.transform.localPosition=center;
                current.visual.SetActive(true);
            }
        }

        public void Preview(IEnumerable<Vector2Int> cells,bool allowed,PlacedAsset? model)
        {
            ClearPreview();
            var material=allowed?good:bad;
            foreach(Vector2Int cell in cells)
                Draw(marker,"Footprint",previewRoot,material,WorldLayout.Point(cell),Quaternion.identity);

            if(!model.HasValue) return;
            var item=model.Value;
            var artItem=art.FindAsset(item.AssetId);
            var mesh=artItem?.prefab?.GetComponent<MeshFilter>()?.sharedMesh;
            if(mesh!=null) Draw(mesh,"Placement ghost",previewRoot,material,
                WorldLayout.VisualOrigin(item.Anchor,artItem.footprint,item.Turns)+Vector3.up*.023f,WorldLayout.Yaw(item.Turns));
        }

        private static void Draw(Mesh mesh,string label,Transform parent,Material material,Vector3 position,Quaternion yaw)
        {
            var go=new GameObject(label);
            go.transform.SetParent(parent,false);
            go.transform.localPosition=position;
            go.transform.localRotation=yaw;
            go.AddComponent<MeshFilter>().sharedMesh=mesh;
            var render=go.AddComponent<MeshRenderer>();
            render.sharedMaterial=material;
            render.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
            render.receiveShadows=false;
        }

        public void ClearPreview()
        {
            if(previewRoot==null) return;
            for(int i=previewRoot.childCount-1;i>=0;i--) Remove(previewRoot.GetChild(i).gameObject);
        }

        private static void Remove(GameObject item)
        {
            if(item==null) return;
            item.SetActive(false);
            if(Application.isPlaying) Destroy(item); else DestroyImmediate(item);
        }

        private void OnDestroy()
        {
            if(Application.isPlaying){Destroy(marker);Destroy(good);Destroy(bad);}
            else {DestroyImmediate(marker);DestroyImmediate(good);DestroyImmediate(bad);}
        }
    }
}
