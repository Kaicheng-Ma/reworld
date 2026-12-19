using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using ReWorld.Contracts;
using Object = UnityEngine.Object;

namespace ReWorld.Art.Editor
{
    /// <summary>Editor factory. All writes stay under the project's generated art directory.</summary>
    public static partial class ArtFactory
    {
        private const string Root = "Assets/GeneratedAssets/Art";
        private const string Resource = Root + "/AssetVisualRegistry.asset";
        private const string PreviewScene = Root + "/ArtPerformance.unity";
        private const string Pivot = "ANCHOR_TILE_CENTER_GROUND";
        private static readonly string[] SampleIds =
            { "broadleaf_tree", "pine_tree", "wooden_cabin", "little_pond", "flower_bed", "snowpine", "winter_lantern" };
        private static readonly string[] TerrainIds = { "GRASS", "SOIL", "SAND", "ROCK", "WATER", "FROST" };

        private sealed class Catalog
        {
            internal readonly JObject Assets;
            internal readonly DioramaModels Models;
            internal readonly JObject Habitats;
            internal Catalog()
            {
                string source = Environment.GetEnvironmentVariable("REWORLD_ART_CONFIG");
                if (string.IsNullOrWhiteSpace(source)) source = "Assets/StreamingAssets/ReWorldConfig";
                JObject Read(string name) => (JObject)RealityEvent.ReadJson(File.ReadAllText(Path.Combine(source,name+".json")));
                Assets = Read("assets");
                if (Assets.Value<int>("schemaVersion") != 1 || Assets.Value<float>("tileSizeMeters") != 1 ||
                    Assets.Value<string>("pivot") != Pivot) throw new InvalidDataException("Art Factory requires the agreed v1 ground pivot.");
                Models = new DioramaModels((JObject)Read("style")["palette"]);
                Habitats = Read("habitats");
            }
            internal IEnumerable<JObject> Items => Assets["assets"].OfType<JObject>();
        }

        private sealed class Output
        {
            internal readonly Catalog Catalog;
            internal readonly Material Material;
            internal readonly Dictionary<string, GameObject> Assets = new Dictionary<string, GameObject>();
            internal readonly Dictionary<string, GameObject> Tiles = new Dictionary<string, GameObject>();
            internal Output(Catalog catalog)
            {
                Catalog = catalog;
                var shader = Shader.Find("ReWorld/Faceted Diorama");
                if (shader == null || !shader.isSupported) throw new InvalidOperationException("Faceted diorama shader is unavailable.");
                Material = StableAsset(new Material(shader) { name = "Diorama Facets", enableInstancing = true }, Root + "/Materials/Facets.mat");
            }
        }

        [MenuItem("ReWorld/Art/Generate sample islands")]
        public static void Samples() => Run(true);

        [MenuItem("ReWorld/Art/Generate and validate all assets")]
        public static void Generate() => Run(false);

        private static void Run(bool samples)
        {
            // Batch mode can start with an untitled scene, which cannot have additive studio scenes.
            if (Application.isBatchMode && string.IsNullOrEmpty(SceneManager.GetActiveScene().path))
                EditorSceneManager.OpenScene("Assets/Scenes/ReWorldMain.unity", OpenSceneMode.Single);
            EnsureFolders("Meshes","Materials","Prefabs","Terrain","Thumbnails","Icons","Effects");
            var output = new Output(new Catalog());
            var rows = output.Catalog.Items.Where(item => !samples || SampleIds.Contains(item.Value<string>("assetId"))).ToArray();
            var entries = new List<AssetVisualRegistry.Entry>();
            foreach (string terrain in TerrainIds)
            {
                var prefab = SaveModel("tile_"+terrain.ToLowerInvariant(), output.Catalog.Models.Tile(terrain.ToLowerInvariant()), output.Material, "Terrain", false);
                output.Tiles.Add(terrain, prefab);
            }
            foreach (var item in rows)
            {
                string id = item.Value<string>("assetId");
                var dimensions = Footprint(item);
                var prefab = SaveModel(id, output.Catalog.Models.Asset(id, dimensions), output.Material, "Prefabs", true);
                output.Assets.Add(id, prefab);
                GameObject subject = NewPrefab(prefab, Vector3.zero, 0, null);
                try
                {
                    var bounds = subject.GetComponent<MeshFilter>().sharedMesh.bounds;
                    var thumb = WithStudio(output, new[] {subject}, bounds, 256, 256);
                    string path = Root + "/Thumbnails/" + id + ".png";
                    WriteBytes(path, thumb);
                    entries.Add(new AssetVisualRegistry.Entry
                    {
                        assetId=id, prefab=prefab, footprint=dimensions, pivot=Pivot,
                        thumbnail=ImportSprite(path),
                        effectId=id is "little_pond" or "crystal_lake" ? "RIPPLE" : null
                    });
                }
                finally { Object.DestroyImmediate(subject); }
            }
            ExportIsland(output, false, false, samples ? "sample-base.png" : "island-base.png");
            ExportIsland(output, true, false, samples ? "sample-winter.png" : "island-winter.png");
            if (!samples)
            {
                ExportIsland(output, false, true, "island-landmarks.png");
                ExportIsland(output, true, true, "island-winter-landmarks.png");
                ContactSheet(entries.Select(item=>item.thumbnail), "assets-overview.png");
                ExportWaterReview(output);
                var registry = ScriptableObject.CreateInstance<AssetVisualRegistry>();
                registry.assets = entries.ToArray();
                registry.terrain = output.Tiles.Select(pair => new AssetVisualRegistry.NamedPrefab {id=pair.Key,prefab=pair.Value}).ToArray();
                registry.effects = GenerateEffects(output);
                registry.icons = GenerateIcons();
                ContactSheet(registry.icons.Select(item=>item.sprite), "icons-overview.png");
                registry = StableAsset(registry, Resource);
                SavePerformanceScene(output, registry);
                ValidateRegistry(output.Catalog, registry);
                ExportManifest(registry);
            }
            AssetDatabase.SaveAssets();
            Debug.Log(samples ? "REWORLD WP06 SAMPLE PASS" : "REWORLD WP06 GENERATION PASS");
        }

        private static void EnsureFolders(params string[] subfolders)
        {
            EnsureFolder(Root);
            foreach (var subfolder in subfolders) EnsureFolder(Root+"/"+subfolder);
        }

        private static void EnsureFolder(string folder)
        {
            if (AssetDatabase.IsValidFolder(folder)) return;
            string parent = folder.Substring(0, folder.LastIndexOf('/'));
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, folder.Substring(parent.Length+1));
        }

        private static T StableAsset<T>(T value, string path) where T : Object
        {
            var previous = AssetDatabase.LoadAssetAtPath<T>(path);
            if (previous == null)
            {
                AssetDatabase.CreateAsset(value,path);
                return value;
            }
            // Updating serialized data in place preserves Unity GUIDs and all downstream references.
            if (previous is Mesh existingMesh && value is Mesh newMesh)
            {
                // Refresh native vertex buffers before the prefab and thumbnail reimport reads the stable mesh.
                existingMesh.Clear(false);
                existingMesh.indexFormat = newMesh.indexFormat;
                existingMesh.vertices = newMesh.vertices;
                existingMesh.normals = newMesh.normals;
                existingMesh.colors32 = newMesh.colors32;
                var surface = new List<Vector4>();
                newMesh.GetUVs(1, surface);
                if (surface.Count > 0) existingMesh.SetUVs(1, surface);
                existingMesh.triangles = newMesh.triangles;
                existingMesh.bounds = newMesh.bounds;
            }
            else EditorUtility.CopySerialized(value, previous);
            EditorUtility.SetDirty(previous);
            AssetDatabase.SaveAssetIfDirty(previous);
            Object.DestroyImmediate(value);
            return previous;
        }

        private static Vector2Int Footprint(JObject item) =>
            new Vector2Int(item["footprint"].Value<int>("width"), item["footprint"].Value<int>("depth"));

        private static GameObject SaveModel(string id, Mesh model, Material palette, string folder, bool selection)
        {
            Mesh saved = StableAsset(model, Root+"/Meshes/"+id+".asset");
            var root = Visual(id, saved, palette, null);
            try
            {
                if (selection)
                {
                    var collider = root.AddComponent<BoxCollider>();
                    collider.isTrigger = true;
                    collider.center = saved.bounds.center;
                    collider.size = saved.bounds.size;
                }
                var prefab = PrefabUtility.SaveAsPrefabAsset(root,Root+"/"+folder+"/"+id+".prefab");
                if (prefab == null) throw new IOException("Prefab save failed for " + id);
                return prefab;
            }
            finally { Object.DestroyImmediate(root); }
        }

        private static GameObject Visual(string name, Mesh mesh, Material material, Transform parent)
        {
            var root = new GameObject(name);
            root.transform.SetParent(parent,false);
            root.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = root.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return root;
        }

        private static GameObject NewPrefab(GameObject prefab, Vector3 position, float yaw, Transform parent)
        {
            var copy = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            copy.transform.SetParent(parent,false);
            copy.transform.localPosition = position;
            copy.transform.localRotation = Quaternion.Euler(0,yaw,0);
            return copy;
        }

        private static string Evidence(string file)
        {
            var folder = Environment.GetEnvironmentVariable("REWORLD_ART_EVIDENCE");
            if (string.IsNullOrWhiteSpace(folder)) folder = Path.Combine("Temp","ReWorld-Art");
            Directory.CreateDirectory(folder);
            return Path.Combine(folder,file);
        }

        private static void WriteBytes(string path, byte[] data)
        {
            if (!File.Exists(path) || !File.ReadAllBytes(path).SequenceEqual(data)) File.WriteAllBytes(path,data);
        }

        private static Sprite ImportSprite(string path)
        {
            AssetDatabase.ImportAsset(path,ImportAssetOptions.ForceSynchronousImport);
            if (!(AssetImporter.GetAtPath(path) is TextureImporter importer)) throw new IOException("Missing texture importer for " + path);
            if (importer.textureType != TextureImporterType.Sprite || importer.mipmapEnabled || !importer.alphaIsTransparency ||
                importer.textureCompression != TextureImporterCompression.Uncompressed)
            {
                importer.textureType=TextureImporterType.Sprite; importer.spriteImportMode=SpriteImportMode.Single;
                importer.mipmapEnabled=false; importer.alphaIsTransparency=true;
                importer.textureCompression=TextureImporterCompression.Uncompressed; importer.SaveAndReimport();
            }
            return AssetDatabase.LoadAssetAtPath<Sprite>(path) ?? throw new IOException("Missing sprite " + path);
        }

        private static void ExportManifest(AssetVisualRegistry registry)
        {
            var rows = new JArray(registry.assets.Select(entry =>
            {
                Mesh mesh = entry.prefab.GetComponent<MeshFilter>().sharedMesh;
                var bounds = mesh.bounds;
                return new JObject
                {
                    ["assetId"]=entry.assetId, ["prefab"]=AssetDatabase.GetAssetPath(entry.prefab),
                    ["thumbnail"]=AssetDatabase.GetAssetPath(entry.thumbnail), ["prefabGuid"]=AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(entry.prefab)),
                    ["thumbnailGuid"]=AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(entry.thumbnail)),
                    ["footprint"]=new JObject { ["width"]=entry.footprint.x,["depth"]=entry.footprint.y },
                    ["pivot"]=entry.pivot, ["effectId"]=entry.effectId, ["triangles"]=mesh.GetIndexCount(0)/3,
                    ["renderers"]=entry.prefab.GetComponentsInChildren<MeshRenderer>().Length,
                    ["boundsMin"]=new JArray(bounds.min.x,bounds.min.y,bounds.min.z), ["boundsMax"]=new JArray(bounds.max.x,bounds.max.y,bounds.max.z)
                };
            }));
            var manifest = new JObject
            {
                ["schemaVersion"]=1,["registry"]=Resource,["assets"]=rows,
                ["terrain"]=new JArray(registry.terrain.Select(x=> new JObject {["id"]=x.id,["guid"]=AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(x.prefab))})),
                ["icons"]=new JArray(registry.icons.Select(x=>new JObject {["id"]=x.id,["path"]=AssetDatabase.GetAssetPath(x.sprite)})),
                ["effects"]=new JArray(registry.effects.Select(x=> new JObject {["id"]=x.effectId,["prefab"]=AssetDatabase.GetAssetPath(x.prefab),["instanceLimit"]=x.instanceLimit}))
            };
            File.WriteAllText(Evidence("asset-manifest.json"),manifest.ToString());
        }

        private static void ValidateWater(GameObject prefab, string id)
        {
            var surface = new List<Vector4>();
            Mesh mesh = prefab?.GetComponent<MeshFilter>()?.sharedMesh;
            mesh?.GetUVs(1,surface);
            if (mesh == null || surface.Count != mesh.vertexCount || !surface.Any(uv=>uv.z > 0))
                throw new InvalidDataException("Missing animated water surface: " + id);
            if (id == "emerald_falls" && (!surface.Any(uv=>uv.z == 2) || !surface.Any(uv=>uv.z == 3)))
                throw new InvalidDataException("Waterfall is missing the flowing channel or impact ripples.");
        }

        public static void Verify()
        {
            var registry = AssetDatabase.LoadAssetAtPath<AssetVisualRegistry>(Resource);
            ValidateRegistry(new Catalog(),registry);
            ExportManifest(registry);
        }

        private static void ValidateRegistry(Catalog catalog, AssetVisualRegistry registry)
        {
            if (registry == null) throw new InvalidDataException("Missing visual registry.");
            var expected = catalog.Items.ToDictionary(x=>x.Value<string>("assetId"));
            if (registry.assets.Length != expected.Count || registry.assets.Select(x=>x.assetId).Distinct().Count()!=expected.Count)
                throw new InvalidDataException("Registry asset IDs do not cover the logic catalog.");
            foreach (var entry in registry.assets)
            {
                if (!expected.TryGetValue(entry.assetId,out var definition) || entry.prefab==null || entry.thumbnail==null ||
                    entry.footprint!=Footprint(definition) || entry.pivot!=Pivot)
                    throw new InvalidDataException("Invalid entry: "+entry.assetId);
                var prefab=entry.prefab;
                var mesh=prefab.GetComponent<MeshFilter>()?.sharedMesh;
                if (mesh == null || mesh.vertexCount<10 || mesh.GetIndexCount(0)%3!=0 || mesh.GetIndexCount(0) > (entry.footprint == Vector2Int.one ? 7200 : 18000) ||
                    prefab.GetComponent<MeshRenderer>()?.sharedMaterial==null || prefab.GetComponent<BoxCollider>()==null ||
                    prefab.GetComponentsInChildren<Component>(true).Any(component=>component==null))
                    throw new InvalidDataException("Invalid model: "+entry.assetId);
                Bounds b=mesh.bounds;
                if (b.min.y<-.07f || b.min.y>.135f || b.min.x<-.53f || b.min.z<-.53f ||
                    b.max.x>entry.footprint.x-.47f || b.max.z>entry.footprint.y-.47f)
                    throw new InvalidDataException($"Footprint or floor mismatch for {entry.assetId}: {b.min} to {b.max}.");
                if (!string.IsNullOrEmpty(entry.effectId) && registry.FindEffect(entry.effectId)==null)
                    throw new InvalidDataException("Missing effect: "+entry.effectId);
            }
            // Validate the same water vertex channel consumed by the runtime shader.
            foreach (string id in new[] {"little_pond","crystal_lake","emerald_falls","butterfly_sanctuary","winter_wonderland"})
                ValidateWater(registry.FindAsset(id)?.prefab, id);
            ValidateWater(registry.FindTerrain("WATER"), "WATER");

            foreach(var terrain in TerrainIds)
                if(registry.FindTerrain(terrain)==null) throw new InvalidDataException("Missing terrain: "+terrain);
            foreach(string id in catalog.Habitats["rules"].Select(x=>x.Value<string>("effectId")))
                if(registry.FindEffect(id)?.prefab==null) throw new InvalidDataException("Missing habitat effect: "+id);
            if(registry.icons.Length!=9 || registry.icons.Select(x=>x.id).Distinct().Count()!=9 || registry.icons.Any(x=>x.sprite==null))
                throw new InvalidDataException("Resource sprites are incomplete.");
            Debug.Log($"REWORLD WP06 VALIDATED: {registry.assets.Length} assets, {registry.terrain.Length} terrain tiles, {registry.icons.Length} icons, {registry.effects.Length} effects.");
        }
    }
}
