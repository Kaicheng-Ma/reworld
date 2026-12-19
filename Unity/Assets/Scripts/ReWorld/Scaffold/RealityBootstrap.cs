using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using ReWorld.Bridge;
using ReWorld.Game;
using UnityEngine;
using UnityEngine.Networking;

namespace ReWorld.Scaffold
{
    /// <summary>Starts the native transport and the normal game reducer in the integration scene.</summary>
    public sealed class RealityBootstrap : MonoBehaviour
    {
        public IRealityProvider Provider { get; private set; }
        public GameEngine Game { get; private set; }
        public GameCatalog Catalog { get; private set; }
        public bool PollNative { get; set; } = true;
        public string GameStartupError { get; private set; }
        private float nextPoll;
        private string lastReportedError;

        private IEnumerator Start()
        {
            var android = new AndroidRealityProvider();
            Provider = android;
#if UNITY_ANDROID && !UNITY_EDITOR
            var reply = Provider.Request("initialize", new JObject { ["schemaVersion"] = 1, ["mode"] = "NORMAL" });
            Debug.Log($"ReWorld Native initialize: {reply.Code}; provider={reply.Data?["provider"]}");
            if (!reply.IsSuccess) { Report(reply.Code); yield break; }

            // StreamingAssets live inside the Android APK and are read through Unity's asynchronous transport.
            var files = new Dictionary<string, string>();
            foreach (string name in GameCatalog.ConfigNames)
            {
                string path = Path.Combine(Application.streamingAssetsPath, "ReWorldConfig", name + ".json");
                using var request = UnityWebRequest.Get(path);
                yield return request.SendWebRequest();
                if (request.result != UnityWebRequest.Result.Success) { Report($"Could not load {name}.json"); yield break; }
                files.Add(name, request.downloadHandler.text);
            }
            try
            {
                Catalog = GameCatalog.Load(files);
                Game = GameEngine.OpenNormal(Catalog, Path.Combine(Application.persistentDataPath, "GameSaves-v1"), android);
                Debug.Log($"ReWorld Game ready: NORMAL; save={Game.SaveStatus}");
            }
            catch (Exception error) { Report(error.Message); }
#else
            yield break;
#endif
        }

        private void Update()
        {
            if (Game == null || !PollNative || Time.unscaledTime < nextPoll) return;
            nextPoll = Time.unscaledTime + 0.5f;
            Game.Tick();
            string issue = Game.LastEventError ?? (Game.SaveStatus == "RECOVERY_REQUIRED" ? Game.SaveStatus : null);
            if (issue != null && issue != lastReportedError) Debug.LogWarning($"ReWorld Game: {issue}");
            lastReportedError = issue;
        }

        private void Report(string reason)
        {
            GameStartupError = reason;
            Debug.LogError($"ReWorld Game startup: {reason}");
        }

        private void OnDestroy() => Game?.Dispose();
    }
}
