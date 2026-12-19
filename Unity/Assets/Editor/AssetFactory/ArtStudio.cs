using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace ReWorld.Art.Editor
{
    public static partial class ArtFactory
    {
        private static readonly Vector3 ViewDirection = new Vector3(1f,.91f,-1.2f).normalized;

        private static Camera StudioCamera(Color background, Vector3 focus, float zoom, float aspect, float height = 9f)
        {
            var camera = new GameObject("Diorama Camera").AddComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = background;
            camera.orthographic = true;
            camera.orthographicSize = zoom;
            camera.aspect = aspect;
            camera.allowHDR = false;
            camera.allowMSAA = false;
            camera.nearClipPlane = .1f;
            camera.farClipPlane = 60;
            camera.transform.position = focus + ViewDirection * height;
            camera.transform.LookAt(focus);
            return camera;
        }

        // One camera and paper background are used for all real prefab thumbnails.
        private static byte[] WithStudio(Output output, IEnumerable<GameObject> subjects, Bounds bounds, int width, int height, bool pedestal = true)
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            Camera camera = null;
            Mesh baseMesh = null;
            Texture2D pixels = null;
            RenderTexture target = null;
            var previous = RenderTexture.active;
            try
            {
                void Isolate(GameObject root)
                {
                    UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(root,scene);
                    foreach (Transform part in root.GetComponentsInChildren<Transform>(true)) part.gameObject.layer=31;
                }
                foreach (var subject in subjects) Isolate(subject);
                if (pedestal)
                {
                    var m = new FacetMesh();
                    float x = Mathf.Max(.48f,bounds.extents.x+.09f), z = Mathf.Max(.43f,bounds.extents.z+.10f);
                    m.At(new Vector3(bounds.center.x,0,bounds.center.z),0,()=>
                    {
                        m.Orb(new Vector3(0,-.072f,0),new Vector3(x+.07f,.047f,z+.09f),output.Catalog.Models.Brown,20,3);
                        m.Orb(new Vector3(0,-.037f,0),new Vector3(x,.057f,z),output.Catalog.Models.Pale,20,4);
                    });
                    baseMesh = m.Build("Thumbnail Stand");
                    var stand = Visual("Stand",baseMesh,output.Material,null);
                    Isolate(stand);
                    bounds.Encapsulate(baseMesh.bounds);
                }
                var dims = bounds.size;
                float diagonal = Mathf.Sqrt(dims.x*dims.x+dims.z*dims.z);
                float zoom = Mathf.Max(.67f, diagonal*.58f, (dims.y*.84f+diagonal*.37f)*.64f);
                if (!pedestal) zoom *= .85f;
                camera = StudioCamera(output.Catalog.Models.Cream,bounds.center,zoom,width/(float)height);
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(camera.gameObject,scene);
                target = new RenderTexture(width,height,24,RenderTextureFormat.ARGB32) { name="ReWorld sheet target", antiAliasing=1 };
                target.Create();
                camera.cullingMask = 1 << 31;
                camera.targetTexture = target;
                var request = new RenderPipeline.StandardRequest { destination=target };
                if (RenderPipeline.SupportsRenderRequest(camera,request)) RenderPipeline.SubmitRenderRequest(camera,request);
                else camera.Render();
                RenderTexture.active = target;
                pixels = new Texture2D(width,height,TextureFormat.RGB24,false);
                pixels.ReadPixels(new Rect(0,0,width,height),0,0,false);
                pixels.Apply();
                var colors=pixels.GetPixels32();
                Color32 background=colors[0];
                if(colors.Count(x=>Mathf.Abs(x.r-background.r)+Mathf.Abs(x.g-background.g)+Mathf.Abs(x.b-background.b)>22)<width*height/150)
                    throw new InvalidOperationException($"Studio capture contains no visible prefab geometry ({background}, {SystemInfo.graphicsDeviceType}).");
                return pixels.EncodeToPNG();
            }
            finally
            {
                RenderTexture.active=previous;
                if(camera!=null) camera.targetTexture=null;
                if(target!=null) {target.Release();Object.DestroyImmediate(target);}
                if(pixels!=null) Object.DestroyImmediate(pixels);
                EditorSceneManager.CloseScene(scene,true);
                if(baseMesh!=null) Object.DestroyImmediate(baseMesh);
            }
        }

        private static void ExportWaterReview(Output output)
        {
            var prefab = output.Assets["emerald_falls"];
            var bounds = prefab.GetComponent<MeshFilter>().sharedMesh.bounds;
            int phaseProperty = Shader.PropertyToID("_ReWorldArtPreviewTime");
            float previous = Shader.GetGlobalFloat(phaseProperty);
            var frames = new byte[2][];
            try
            {
                for (int i=0; i<frames.Length; i++)
                {
                    Shader.SetGlobalFloat(phaseProperty, i==0 ? .12f : .58f);
                    var instance = NewPrefab(prefab,Vector3.zero,0,null);
                    try { frames[i] = WithStudio(output,new[] {instance},bounds,720,630); }
                    finally { Object.DestroyImmediate(instance); }
                    WriteBytes(Evidence($"emerald-falls-phase-{i+1}.png"),frames[i]);
                }
                if (frames[0].SequenceEqual(frames[1]))
                    throw new InvalidOperationException("Waterfall phase captures did not show moving water.");
            }
            finally { Shader.SetGlobalFloat(phaseProperty, previous); }
            Debug.Log("REWORLD WP06 WATER PASS: waterfall phase images differ.");
        }

        private static void ExportIsland(Output output, bool winter, bool landmarks, string filename)
        {
            var root = new GameObject("Island Preview");
            var platform=output.Catalog.Models.Platform(4);
            try
            {
                Visual("Island edge",platform,output.Material,root.transform);
                FillTiles(output,root.transform, 4, winter);
                if (landmarks && winter)
                {
                    Put("winter_wonderland",1,2); Put("crystal_lake",0,0); Put("festive_tree",3,3);
                    Put("winter_lantern",2,0); Put("snowpine",3,1); Put("snowpine",0,3);
                }
                else if (landmarks)
                {
                    Put("emerald_falls",0,2); Put("world_tree",2,2); Put("butterfly_sanctuary",2,0);
                    Put("garden_bench",1,1); Put("starlight_lantern",1,0); Put("flower_bed",0,0);
                }
                else if (winter)
                {
                    Put("snowpine",0,3); Put("snowpine",3,3); Put("wooden_cabin",2,2);
                    Put("snowpine",3,0); Put("little_pond",0,1); Put("winter_lantern",1,1);
                    Put("winter_lantern",2,0); Put("snowpine",0,2);
                }
                else
                {
                    Put("broadleaf_tree",0,3); Put("pine_tree",3,3); Put("wooden_cabin",2,2);
                    Put("pine_tree",0,2); Put("little_pond",2,0); Put("flower_bed",0,0);
                    Put("flower_bed",1,2); Put("flower_bed",3,1);
                }
                void Put(string id,int x,int z)
                {
                    if(output.Assets.TryGetValue(id,out var prefab))
                        NewPrefab(prefab,new Vector3(x,0,z),0,root.transform);
                }
                var bounds = new Bounds(new Vector3(1.5f,.56f,1.5f),new Vector3(4.25f,2.2f,4.25f));
                File.WriteAllBytes(Evidence(filename),WithStudio(output,new[] {root},bounds,1120,880,false));
            }
            finally
            {
                if (root!=null) Object.DestroyImmediate(root);
                Object.DestroyImmediate(platform);
            }
        }

        private static void FillTiles(Output output, Transform parent, int size, bool winter)
        {
            for(int z=0;z<size;z++)
                for(int x=0;x<size;x++)
                {
                    string tile = x==1 && z<size-1 ? (winter ? "SAND" : "SOIL") :
                        x==0 && z==1 && !winter ? "WATER" :
                        winter ? (x+z)%7==0 ? "ROCK" : "FROST" : (x+2*z)%7==3 ? "SAND" : "GRASS";
                    NewPrefab(output.Tiles[tile],new Vector3(x,0,z),90*((x+z*3)%4),parent);
                }
        }

        private static void ContactSheet(IEnumerable<Sprite> items, string filename)
        {
            const int cell=192, cols=5, inset=5;
            var entries=items.ToArray();
            int rows=(entries.Length+cols-1)/cols;
            var sheet=new Texture2D(cols*cell,rows*cell,TextureFormat.RGB24,false);
            try
            {
                Color32 paper=FacetMesh.Hex("E5DECD");
                sheet.SetPixels32(Enumerable.Repeat(paper,sheet.width*sheet.height).ToArray());
                for(int i=0;i<entries.Length;i++)
                {
                    var input=new Texture2D(2,2,TextureFormat.RGBA32,false);
                    try
                    {
                        input.LoadImage(File.ReadAllBytes(AssetDatabase.GetAssetPath(entries[i])));
                        int side=cell-inset*2;
                        var tile=new Color[side*side];
                        Color backdrop=FacetMesh.Hex("F4F1E7");
                        for(int y=0;y<side;y++)
                            for(int x=0;x<side;x++)
                            {
                                Color sample=input.GetPixelBilinear(x/(float)side,y/(float)side);
                                tile[y*side+x]=Color.Lerp(backdrop,sample,sample.a);
                            }
                        sheet.SetPixels(i%cols*cell+inset,(rows-1-i/cols)*cell+inset,side,side,tile);
                    }
                    finally { Object.DestroyImmediate(input); }
                }
                sheet.Apply(); File.WriteAllBytes(Evidence(filename),sheet.EncodeToPNG());
            }
            finally { Object.DestroyImmediate(sheet); }
        }

        private static void SavePerformanceScene(Output output, AssetVisualRegistry registry)
        {
            var previouslyActive = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            var scene=EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Additive);
            UnityEngine.SceneManagement.SceneManager.SetActiveScene(scene);
            try
            {
                var small=PerformanceIsland(output,registry,4);
                var large=PerformanceIsland(output,registry,10);
                large.SetActive(false);
                var camera=StudioCamera(output.Catalog.Models.Cream,new Vector3(1.5f,.35f,1.5f),3.05f,1.4f,15);
                var probe=camera.gameObject.AddComponent<ArtPerformanceProbe>();
                probe.small=small; probe.large=large;
                if(!EditorSceneManager.SaveScene(scene,PreviewScene)) throw new IOException("Could not save performance scene.");
            }
            finally
            {
                if(previouslyActive.IsValid() && previouslyActive.isLoaded) UnityEngine.SceneManagement.SceneManager.SetActiveScene(previouslyActive);
                EditorSceneManager.CloseScene(scene,true);
            }
        }

        private static GameObject PerformanceIsland(Output output, AssetVisualRegistry registry, int size)
        {
            var root=new GameObject("Island "+size + "×"+size);
            Visual("Island edge",StableAsset(output.Catalog.Models.Platform(size),Root+"/Meshes/platform_"+size+".asset"),output.Material,root.transform);
            FillTiles(output,root.transform,size,false);
            var models=registry.assets.Where(x=>x.footprint==Vector2Int.one).ToArray();
            for(int z=0;z<size;z++)
                for(int x=0;x<size;x++)
                {
                    if(x==1 || (x+2*z)%5==0) continue;
                    var model=models[(x*7+z*3)%models.Length];
                    NewPrefab(model.prefab,new Vector3(x,0,z),0,root.transform);
                }
            var effects=new[] {"BUTTERFLY","BIRD","RIPPLE","SNOW"};
            for(int i=0;i<(size==4 ? 2 : 4);i++)
                NewPrefab(registry.FindEffect(effects[i]).prefab,new Vector3(i+(size-4)*.45f,.12f,(size-1)*.56f),0,root.transform);
            return root;
        }
    }
}
