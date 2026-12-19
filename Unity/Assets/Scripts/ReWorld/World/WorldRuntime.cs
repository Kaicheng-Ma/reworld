using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using ReWorld.Art;
using ReWorld.Game;
using ReWorld.Scaffold;
using UnityEngine;
using UnityEngine.Networking;

namespace ReWorld.World
{
    /// <summary>Normal mode waits for the main game state. The separate test scene can opt in to DEBUG.</summary>
    public sealed class WorldRuntime : MonoBehaviour
    {
        public RealityBootstrap bootstrap;
        public AssetVisualRegistry registry;
        public Shader previewShader;
        public bool standaloneDebug;
        public bool visibleOnStart=true;
        public Camera fallbackCamera;
        public Camera islandCamera;
        public WorldView renderView;
        public IslandCamera input;
        public WorldController Controller { get; private set; }
        public GameEngine Game { get; private set; }
        public GameCatalog Catalog { get; private set; }
        public string StartupError { get; private set; }
        public bool Visible { get; private set; }
        public bool IsSelfTest { get; private set; }
        private bool ownsEngine;
        private const int PreviewIslandSize = 6;

        private IEnumerator Start()
        {
            SetVisible(false);
            int initialFrame = 4;
            if(standaloneDebug)
            {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                var files=new Dictionary<string,string>();
                foreach(string name in GameCatalog.ConfigNames)
                {
                    string path=Path.Combine(Application.streamingAssetsPath,"ReWorldConfig",name+".json");
#if UNITY_ANDROID && !UNITY_EDITOR
                    using var request=UnityWebRequest.Get(path);
                    yield return request.SendWebRequest();
                    if(request.result!=UnityWebRequest.Result.Success){Fail("Could not load "+name);yield break;}
                    files.Add(name,request.downloadHandler.text);
#else
                    if(!File.Exists(path)){Fail("Could not load "+name);yield break;}
                    files.Add(name,File.ReadAllText(path));
#endif
                }
                try
                {
                    Catalog=GameCatalog.Load(files);
                    IsSelfTest=ReadSelfTest();
                    var folder=IsSelfTest?"WorldPlayground-Test-"+Guid.NewGuid().ToString("N"):"WorldPlayground";
                    Game=GameEngine.OpenDebug(Catalog,Path.Combine(Application.persistentDataPath,folder));
                    ownsEngine=true;
                }
                catch(Exception error){Fail(error.Message);}
                if(Game==null) yield break;
                // The device smoke fixture keeps its original economy and edge coordinates.
                initialFrame = IsSelfTest ? 4 : Mathf.Min(PreviewIslandSize,Catalog.MaxIslandSize);
                var prepare=Game.PrepareStandaloneBuilder(initialFrame);
                if(prepare.Code=="PENDING")
                {
                    while(Game.SaveStatus=="PENDING") {Game.Tick();yield return null;}
                    if(Game.SaveStatus!="SAVED"){Fail(Game.SaveStatus);yield break;}
                }
                else if(prepare.Code!="NO_CHANGE"){Fail(prepare.Code);yield break;}
#else
                Fail("DEBUG scene requires a development player.");
                yield break;
#endif
            }
            else
            {
                if(bootstrap==null){Fail("Missing game host.");yield break;}
                while(bootstrap.Game==null && bootstrap.GameStartupError==null) yield return null;
                if(bootstrap.Game==null){Fail(bootstrap.GameStartupError);yield break;}
                Game=bootstrap.Game;Catalog=bootstrap.Catalog;
            }

            renderView.Configure(registry,previewShader);
            BindEngine(Game);
            input.Configure(Catalog.MaxIslandSize,initialFrame);
            input.Tap=Controller.SelectTile;
            SetVisible(visibleOnStart);
            Controller.Tick();
            Debug.Log($"ReWorld World ready mode={Game.Mode} tiles={Controller.Layout?.Tiles.Count ?? 0}");
#if DEVELOPMENT_BUILD && UNITY_ANDROID && !UNITY_EDITOR
            if(IsSelfTest) StartCoroutine(WorldDeviceSmoke.Run(this));
#endif
        }

        private void Update()
        {
            if(Controller==null) return;
            if(ownsEngine) Game.Tick();
            if(Visible || Controller.IsWorking) Controller.Tick();
        }

        /// <summary>Switches the builder between explicitly selected, independently saved modes.</summary>
        public bool BindEngine(GameEngine engine)
        {
            if(engine==null || Catalog==null || Controller?.IsWorking==true) return false;
            Controller?.Cancel();
            Game=engine;
            Controller=new WorldController(engine,Catalog,registry,renderView);
            input.Tap=Controller.SelectTile;
            Controller.Tick();
            return true;
        }

        public void SetVisible(bool value)
        {
            Visible=value;
            if(islandCamera!=null) islandCamera.enabled=value;
            if(input!=null) input.enabled=value;
            if(renderView!=null) renderView.gameObject.SetActive(value);
            if(fallbackCamera!=null) fallbackCamera.enabled=!value;
        }

        private void Fail(string error)
        {
            StartupError=error;
            Debug.LogError("ReWorld world setup: "+error);
        }

        private static bool ReadSelfTest()
        {
#if DEVELOPMENT_BUILD && UNITY_ANDROID && !UNITY_EDITOR
            using var unity=new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using var activity=unity.GetStatic<AndroidJavaObject>("currentActivity");
            using var intent=activity.Call<AndroidJavaObject>("getIntent");
            return intent.Call<bool>("getBooleanExtra","wp07_self_test",false);
#else
            return false;
#endif
        }

        private void OnDestroy()
        {
            if(ownsEngine) Game?.Dispose();
        }
    }
}
