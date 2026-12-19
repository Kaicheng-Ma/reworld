using System;
using System.IO;
using System.Linq;
using ReWorld.Art;
using ReWorld.Scaffold;
using ReWorld.World;
using ReWorld.UI;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace ReWorld.Editor
{
    /// <summary>Rebuilds the shell prefab and its scene bindings without touching WP06 assets.</summary>
    public static class Wp08Build
    {
        private const string ScenePath="Assets/Scenes/ReWorldMain.unity";
        private const string Folder="Assets/GeneratedAssets/UI";
        private const string PrefabPath=Folder+"/ReWorldShell.prefab";
        private const string Hero=Folder+"/IslandIllustration.png";
        private const string Registry="Assets/GeneratedAssets/Art/AssetVisualRegistry.asset";

        [MenuItem("ReWorld/UI/Prepare app shell")]
        public static void Prepare()
        {
            if(!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())return;
            if(!AssetDatabase.IsValidFolder(Folder))AssetDatabase.CreateFolder("Assets/GeneratedAssets","UI");
            if(AssetImporter.GetAtPath(Hero) is TextureImporter image)
            {
                image.textureType=TextureImporterType.Sprite;image.spriteImportMode=SpriteImportMode.Single;
                image.mipmapEnabled=false;image.maxTextureSize=1024;image.SaveAndReimport();
            }
            var registry=AssetDatabase.LoadAssetAtPath<AssetVisualRegistry>(Registry);
            var artwork=AssetDatabase.LoadAssetAtPath<Sprite>(Hero);
            if(registry==null || artwork==null)throw new BuildFailedException("WP06 visual registry or island illustration missing.");
            var scene=EditorSceneManager.OpenScene(ScenePath);
            var bootstrap=scene.GetRootGameObjects().Select(x=>x.GetComponentInChildren<RealityBootstrap>(true)).FirstOrDefault(x=>x!=null);
            if(bootstrap==null)throw new BuildFailedException("Normal game host missing.");
            var world=bootstrap.GetComponentInChildren<WorldRuntime>(true);
            var slot=bootstrap.transform.Find("UI");
            if(world==null || slot==null)throw new BuildFailedException("World runtime or UI slot missing.");
            var previous=slot.GetComponentInChildren<ReWorldShell>(true);
            if(previous!=null && PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(previous.gameObject)!=PrefabPath)
                throw new BuildFailedException("UI slot already contains a different shell.");
            if(previous==null)
            {
                var root=new GameObject("ReWorld app",typeof(RectTransform));
                var shell=root.AddComponent<ReWorldShell>();shell.art=registry;shell.islandIllustration=artwork;
                var prefab=PrefabUtility.SaveAsPrefabAsset(root,PrefabPath);
                UnityEngine.Object.DestroyImmediate(root);
                root=(GameObject)PrefabUtility.InstantiatePrefab(prefab,scene);
                root.transform.SetParent(slot,false);
                previous=root.GetComponent<ReWorldShell>();
            }
            previous.bootstrap=bootstrap;previous.world=world;previous.art=registry;previous.islandIllustration=artwork;
            PrefabUtility.RecordPrefabInstancePropertyModifications(previous);
            world.visibleOnStart=false;
            EditorUtility.SetDirty(world);
            var events=scene.GetRootGameObjects().Select(x=>x.GetComponentInChildren<EventSystem>(true)).FirstOrDefault(x=>x!=null);
            if(events==null) events=new GameObject("EventSystem").AddComponent<EventSystem>();
            var input=events.GetComponent<InputSystemUIInputModule>();
            if(input==null)input=events.gameObject.AddComponent<InputSystemUIInputModule>();
            if(input.actionsAsset==null)input.AssignDefaultActions();
            EditorUtility.SetDirty(input);
            if(!EditorSceneManager.SaveScene(scene))throw new IOException("Could not save the app shell scene.");
            AssetDatabase.SaveAssets();
            Debug.Log("REWORLD WP08 SHELL PREPARED");
        }

        public static void Verify()
        {
            Wp07Build.Verify();
            var prefab=AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
            if(prefab==null)throw new BuildFailedException("Run WP08 Prepare before building.");
            var scratch=UnityEngine.Object.Instantiate(prefab);
            try
            {
                var shell=scratch.GetComponent<ReWorldShell>();shell.EnsureCanvas();
                foreach(ReWorldShell.Page page in Enum.GetValues(typeof(ReWorldShell.Page)))
                {
                    shell.Navigate(page);
                    if(shell.CurrentPage!=page||!scratch.GetComponentsInChildren<Button>().Any())
                        throw new BuildFailedException("Page failed to bind: "+page);
                    if(page!=ReWorldShell.Page.World)
                    {
                        var fixedRows=scratch.GetComponentsInChildren<LayoutElement>()
                            .Where(component=>component.name=="App header"||component.name=="Primary tabs").ToArray();
                        if(fixedRows.Length!=2 || fixedRows.Any(component=>component.flexibleHeight!=0))
                            throw new BuildFailedException("Header and tabs must keep fixed height.");
                    }
                }
                if(!ExploreMapView.TryRegion("grid-v1:-125:456",out var point) ||
                   point!=new Vector2Int(-125,456) || ExploreMapView.TryRegion("invalid:12:1",out _))
                    throw new BuildFailedException("Unexpected viewport coordinate parser.");
                // The landscape camera must begin after the tools and stop at the safe-area edge.
                var viewport=ReWorldShell.BuilderViewport(new Rect(90,20,2090,1040),
                    new Vector2(2240,1080),640);
                if(!Mathf.Approximately(viewport.xMin*2240,640) ||
                   !Mathf.Approximately(viewport.xMax*2240,2180) ||
                   !Mathf.Approximately(viewport.yMin*1080,20) ||
                   !Mathf.Approximately(viewport.yMax*1080,1060))
                    throw new BuildFailedException("Builder viewport must respect the tool rail and safe area.");
                Debug.Log("REWORLD WP08 PASS six pages, navigation, signed-grid and builder viewport validation");
            }
            finally{UnityEngine.Object.DestroyImmediate(scratch);}
        }

        public static void BuildAndroid()
        {
            Verify();
            BuildIntegratedAndroid("WP08", "0.1.0", 1);
        }

        // WP09 builds the same integrated scene with a distinct on-device version.
        internal static void BuildIntegratedAndroid(string workPackage, string version, int versionCode)
        {
            string output=Environment.GetEnvironmentVariable("REWORLD_APK");
            if(string.IsNullOrWhiteSpace(output))throw new BuildFailedException("APK output missing.");
            PlayerSettings.productName="Re:World";
            PlayerSettings.bundleVersion=version;
            PlayerSettings.Android.bundleVersionCode=versionCode;
            PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android,"edu.dku.reworld");
            PlayerSettings.SetScriptingBackend(NamedBuildTarget.Android,ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.applicationEntry=AndroidApplicationEntry.Activity;
            PlayerSettings.Android.minSdkVersion=AndroidSdkVersions.AndroidApiLevel29;
            PlayerSettings.Android.targetSdkVersion=(AndroidSdkVersions)36;
            PlayerSettings.Android.targetArchitectures=AndroidArchitecture.ARM64;
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android,false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.Android,new[]{GraphicsDeviceType.OpenGLES3});
            PlayerSettings.defaultInterfaceOrientation=UIOrientation.Portrait;
            PlayerSettings.Android.useCustomKeystore=false;
            EditorUserBuildSettings.buildAppBundle=false;
            var report=BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes=new[]{ScenePath},target=BuildTarget.Android,locationPathName=output,options=BuildOptions.Development
            });
            if(report.summary.result!=BuildResult.Succeeded)throw new BuildFailedException(workPackage+" Android failed: "+report.summary.result);
            Debug.Log($"REWORLD {workPackage} NORMAL-DEFAULT APK BUILT version={version} code={versionCode}");
        }
    }
}
