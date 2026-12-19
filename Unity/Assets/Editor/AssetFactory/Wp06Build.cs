using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.Rendering;

namespace ReWorld.Editor
{
    /// <summary>Packages a dedicated art benchmark without replacing the user's main Re:World installation.</summary>
    public static class Wp06Build
    {
        public static void Verify()
        {
            Wp05Build.Verify();
            ReWorld.Art.Editor.ArtFactory.Verify();
        }

        public static void BuildAndroid()
        {
            Verify();
            const string scene = "Assets/GeneratedAssets/Art/ArtPerformance.unity";
            string output = Environment.GetEnvironmentVariable("REWORLD_APK");
            if (!File.Exists(scene) || string.IsNullOrWhiteSpace(output))
                throw new BuildFailedException("Missing ArtPerformance scene or APK output directory.");

            // Build script runs this method in a disposable staged project.
            PlayerSettings.productName = "Re:World Art Preview";
            PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android,"edu.dku.reworld.artpreview");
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
                scenes=new[]{scene},target=BuildTarget.Android,locationPathName=output,options=BuildOptions.None
            });
            if(report.summary.result!=BuildResult.Succeeded)
                throw new BuildFailedException("WP06 art preview failed: "+report.summary.result);
            Debug.Log("REWORLD WP06 ART PREVIEW APK BUILT");
        }
    }
}
