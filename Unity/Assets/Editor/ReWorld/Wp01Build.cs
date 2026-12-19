using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using ReWorld.Bridge;
using ReWorld.Contracts;
using ReWorld.Scaffold;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace ReWorld.Editor
{
    /// <summary>Creates one integration host and verifies the shared contract in Unity batch mode.</summary>
    public static class Wp01Build
    {
        private const string ScenePath = "Assets/Scenes/ReWorldMain.unity";

        [MenuItem("ReWorld/Scaffold/Create Main Scene")]
        public static void CreateMainScene()
        {
            if (File.Exists(ScenePath))
            {
                if (AssetDatabase.LoadAssetAtPath<SceneAsset>(ScenePath) == null)
                    throw new BuildFailedException("ReWorldMain exists but cannot be opened.");
                return;
            }

            Directory.CreateDirectory("Assets/Scenes");
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var root = new GameObject("ReWorld");
            root.AddComponent<RealityBootstrap>();
            foreach (string slot in new[] { "World", "Art", "UI" })
                new GameObject(slot).transform.SetParent(root.transform, false);

            var camera = new GameObject("Main Camera").AddComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.9569f, 0.9451f, 0.9059f);
            camera.orthographic = true;

            if (!EditorSceneManager.SaveScene(scene, ScenePath))
                throw new BuildFailedException("Cannot save the ReWorld integration scene.");
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) }
                .Concat(EditorBuildSettings.scenes.Where(existing => existing.path != ScenePath)).ToArray();
        }

        public static void Verify()
        {
            string fixture = Required("REWORLD_FIXTURES");
            var vectors = (JArray)RealityEvent.ReadJson(File.ReadAllText(fixture));
            foreach (JObject vector in vectors)
            {
                string name = vector.Value<string>("name");
                string errorCode = vector.Value<string>("error");
                try
                {
                    var parsed = RealityEvent.Parse((JObject)vector["input"]);
                    string identity = FormattableString.Invariant($"{parsed.EventId}|{parsed.Mode}|{parsed.Type}|{parsed.SessionId}|{parsed.OccurredAtUtc}|{parsed.GameDate}|{parsed.Sequence}");
                    if (errorCode != null || identity != vector.Value<string>("want"))
                        throw new BuildFailedException($"Wire signature mismatch: {name}");
                }
                catch (ContractException error) when (error.Code == errorCode) { }
            }

            var accepted = vectors.OfType<JObject>().Where(vector => vector["error"] == null)
                .Select(vector => (JObject)vector["input"]);
            var mock = new DebugRealityProvider(accepted);
            var normal = mock.Request("initialize", new JObject { ["schemaVersion"] = 1, ["mode"] = "NORMAL" });
            var debug = mock.Request("initialize", new JObject { ["schemaVersion"] = 1, ["mode"] = "DEBUG" });
            var batch = mock.Request("readPendingEvents", new JObject { ["limit"] = 5 });
            var events = batch.Data?["events"] as JArray;
            if (normal.IsSuccess || !debug.IsSuccess || events?.Count != 1 || events[0].Value<string>("mode") != "DEBUG")
                throw new BuildFailedException("Fixture provider must remain DEBUG-only.");
            var ack = new JObject { ["ids"] = new JArray(events[0].Value<string>("eventId")) };
            if (!mock.Request("ackEvents", ack).IsSuccess || !mock.Request("ackEvents", ack).IsSuccess ||
                ((JArray)mock.Request("readPendingEvents", new JObject { ["limit"] = 5 }).Data["events"]).Count != 0 ||
                new AndroidRealityProvider().Request("readPendingEvents").Code != "NATIVE_UNAVAILABLE")
                throw new BuildFailedException("Replay acknowledgement or Native isolation failed.");

            CreateMainScene();
            Debug.Log($"REWORLD WP01 PASS: {vectors.Count} shared vectors; DEBUG isolation and idempotent acknowledgement; scene validated.");
        }

        public static void BuildAndroid()
        {
            Verify();
            // Apply the Android baseline proven by WP00 to this build workspace.
            PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android, "edu.dku.reworld");
            PlayerSettings.SetScriptingBackend(NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.applicationEntry = AndroidApplicationEntry.Activity;
            PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel29;
            PlayerSettings.Android.targetSdkVersion = (AndroidSdkVersions)36;
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.OpenGLES3 });
            PlayerSettings.defaultInterfaceOrientation = UIOrientation.Portrait;
            PlayerSettings.Android.useCustomKeystore = false;
            EditorUserBuildSettings.buildAppBundle = false;

            var result = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { ScenePath },
                target = BuildTarget.Android,
                locationPathName = Required("REWORLD_APK"),
                options = BuildOptions.None
            });

            if (result.summary.result != BuildResult.Succeeded)
                throw new BuildFailedException($"ReWorld Android build failed: {result.summary.result}");
            Debug.Log("REWORLD WP01 APK built.");
        }

        private static string Required(string name) =>
            Environment.GetEnvironmentVariable(name) ?? throw new BuildFailedException($"Missing {name}");
    }
}
