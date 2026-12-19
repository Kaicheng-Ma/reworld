using System;
using System.IO;
using System.Linq;
using ReWorld.Art;
using ReWorld.Game;
using ReWorld.Scaffold;
using ReWorld.World;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace ReWorld.Editor
{
    /// <summary>Assembles the production world binding and packages a separate DEBUG test host.</summary>
    public static class Wp07Build
    {
        private const string Main="Assets/Scenes/ReWorldMain.unity";
        private const string DirectoryPath="Assets/GeneratedAssets/World";
        private const string Playground=DirectoryPath+"/WorldPlayground.unity";
        private const string Registry="Assets/GeneratedAssets/Art/AssetVisualRegistry.asset";

        [MenuItem("ReWorld/World/Prepare scene and playground")]
        public static void Prepare()
        {
            if(!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            var registry=AssetDatabase.LoadAssetAtPath<AssetVisualRegistry>(Registry);
            var shader=Shader.Find("ReWorld/World Overlay");
            if(registry==null || shader==null) throw new BuildFailedException("WP06 registry or world overlay is missing.");
            if(!AssetDatabase.IsValidFolder(DirectoryPath)) AssetDatabase.CreateFolder("Assets/GeneratedAssets","World");
            var main=EditorSceneManager.OpenScene(Main);
            var bootstrap=main.GetRootGameObjects().Select(root=>root.GetComponentInChildren<RealityBootstrap>(true)).FirstOrDefault(x=>x!=null);
            if(bootstrap==null) throw new BuildFailedException("Missing normal game host.");
            var slot=bootstrap.transform.Find("World");
            if(slot==null) throw new BuildFailedException("Missing World scene slot.");
            var fallback=main.GetRootGameObjects().SelectMany(root=>root.GetComponentsInChildren<Camera>(true))
                .FirstOrDefault(camera=>!camera.transform.IsChildOf(slot));
            Assemble(slot.gameObject,registry,shader,bootstrap,fallback,false);
            if(!EditorSceneManager.SaveScene(main)) throw new IOException("Could not save the normal world binding.");

            Scene scene=EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
            var root=new GameObject("World Playground");
            var sandbox=Assemble(root,registry,shader,null,null,true);
            var panel=root.AddComponent<WorldPreviewPanel>();
            panel.world=sandbox;
            if(!EditorSceneManager.SaveScene(scene,Playground)) throw new IOException("Could not save the DEBUG playground.");
            AssetDatabase.SaveAssets();
            Debug.Log("REWORLD WP07 SCENES PREPARED");
        }

        private static WorldRuntime Assemble(GameObject host,AssetVisualRegistry art,Shader shader,RealityBootstrap bootstrap,
            Camera fallback,bool debug)
        {
            var runtime=Ensure<WorldRuntime>(host);
            var cameraChild=host.transform.Find("Island Camera");
            var cameraRoot=cameraChild!=null ? cameraChild.gameObject : new GameObject("Island Camera");
            cameraRoot.transform.SetParent(host.transform,false);
            var camera=Ensure<Camera>(cameraRoot);
            camera.clearFlags=CameraClearFlags.SolidColor;
            camera.backgroundColor=new Color(.957f,.945f,.906f);
            camera.orthographic=true;camera.orthographicSize=3.15f;camera.nearClipPlane=.1f;camera.farClipPlane=60f;
            camera.allowHDR=false;camera.allowMSAA=false;camera.enabled=false;
            var driver=Ensure<IslandCamera>(cameraRoot);
            driver.enabled=false;
            var visualChild=host.transform.Find("Island Visuals");
            var visual=visualChild!=null ? visualChild.gameObject : new GameObject("Island Visuals");
            visual.transform.SetParent(host.transform,false);
            runtime.registry=art;runtime.previewShader=shader;runtime.bootstrap=bootstrap;runtime.fallbackCamera=fallback;
            runtime.standaloneDebug=debug;runtime.islandCamera=camera;runtime.input=driver;
            runtime.renderView=Ensure<WorldView>(visual);
            return runtime;
        }

        // Unity missing components may be managed wrappers that compare as null.
        private static T Ensure<T>(GameObject host) where T : Component
        {
            var found=host.GetComponent<T>();
            return found!=null ? found : host.AddComponent<T>();
        }

        public static void Verify()
        {
            Wp06Build.Verify();
            if(AssetDatabase.LoadAssetAtPath<SceneAsset>(Playground)==null)
                throw new BuildFailedException("Run Prepare before WP07 verification.");
            string config="Assets/StreamingAssets/ReWorldConfig";
            var files=GameCatalog.ConfigNames.ToDictionary(name=>name,name=>File.ReadAllText(Path.Combine(config,name+".json")));
            WorldVerification.Run(GameCatalog.Load(files),AssetDatabase.LoadAssetAtPath<AssetVisualRegistry>(Registry),
                Shader.Find("ReWorld/World Overlay"));
        }

        public static void BuildAndroid()
        {
            Verify();
            string output=Environment.GetEnvironmentVariable("REWORLD_APK");
            if(string.IsNullOrWhiteSpace(output)) throw new BuildFailedException("Missing APK output file.");
            PlayerSettings.productName="Re:World World Preview";
            PlayerSettings.bundleVersion="0.2.4";
            PlayerSettings.Android.bundleVersionCode=6;
            PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android,"edu.dku.reworld.worldpreview");
            PlayerSettings.SetScriptingBackend(NamedBuildTarget.Android,ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.applicationEntry=AndroidApplicationEntry.Activity;
            PlayerSettings.Android.minSdkVersion=AndroidSdkVersions.AndroidApiLevel29;
            PlayerSettings.Android.targetSdkVersion=(AndroidSdkVersions)36;
            PlayerSettings.Android.targetArchitectures=AndroidArchitecture.ARM64;
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android,false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.Android,new[]{GraphicsDeviceType.OpenGLES3});
            PlayerSettings.defaultInterfaceOrientation=UIOrientation.LandscapeLeft;
            PlayerSettings.Android.useCustomKeystore=false;
            EditorUserBuildSettings.buildAppBundle=false;
            var report=BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes=new[]{Playground},target=BuildTarget.Android,locationPathName=output,options=BuildOptions.Development
            });
            if(report.summary.result!=BuildResult.Succeeded)
                throw new BuildFailedException("WP07 preview build failed: "+report.summary.result);
            Debug.Log("REWORLD WP07 WORLD PREVIEW APK BUILT");
        }
    }
}
