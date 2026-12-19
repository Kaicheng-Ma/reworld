using System.Linq;
using ReWorld.Scaffold;
using ReWorld.UI;
using UnityEditor.Build;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace ReWorld.Editor
{
    /// <summary>Builds and checks the versioned integration candidate using the production scene.</summary>
    public static class Wp09Build
    {
        public static void Verify()
        {
            Wp08Build.Verify();
            var scene = EditorSceneManager.OpenScene("Assets/Scenes/ReWorldMain.unity");
            var shell = scene.GetRootGameObjects()
                .SelectMany(root => root.GetComponentsInChildren<ReWorldShell>(true)).Single();
            var world = shell.world;
            if (shell.bootstrap == null || world == null || world.bootstrap != shell.bootstrap ||
                world.standaloneDebug || world.visibleOnStart || world.islandCamera == null ||
                shell.art == null || world.registry != shell.art)
                throw new BuildFailedException("WP09 scene must bind the normal host, shell and shared world registry.");
            var hosts = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<RealityBootstrap>(true));
            if (hosts.Count() != 1)
                throw new BuildFailedException("WP09 requires exactly one native host.");
            Debug.Log("REWORLD WP09 PASS single normal host, shell, world and shared art bindings");
        }

        public static void BuildAndroid()
        {
            Verify();
            UnityEditor.PlayerSettings.Android.forceInternetPermission=true;
            Wp08Build.BuildIntegratedAndroid("WP09", "0.2.6", 8);
        }
    }
}
