using System;
using System.IO;
using System.Linq;
using ReWorld.Game;
using UnityEngine;

namespace ReWorld.Editor
{
    /// <summary>Tests and packages the gameplay reducer through the existing build scene.</summary>
    public static class Wp05Build
    {
        public static void Verify()
        {
            Wp01Build.Verify();
            string data = "Assets/StreamingAssets/ReWorldConfig";
            var files = GameCatalog.ConfigNames.ToDictionary(name => name, name => File.ReadAllText(Path.Combine(data, name + ".json")));
            var root = Path.Combine(Path.GetFullPath("Temp"), "WP05-Checks");
            int count = EconomyVerification.Run(GameCatalog.Load(files), root, message => Debug.Log("REWORLD WP05 " + message));
            Debug.Log($"REWORLD WP05 PASS: {count} acceptance groups.");
        }

        public static void BuildAndroid()
        {
            Verify();
            Wp01Build.BuildAndroid();
            Debug.Log("REWORLD WP05 APK built.");
        }
    }
}
