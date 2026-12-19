using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using ReWorld.Art;
using ReWorld.Bridge;
using ReWorld.Contracts;
using ReWorld.Game;
using ReWorld.Scaffold;
using ReWorld.World;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace ReWorld.UI
{
    /// <summary>Production UGUI shell. Native work and saved game rules stay in their existing providers.</summary>
    [RequireComponent(typeof(Canvas),typeof(CanvasScaler),typeof(GraphicRaycaster))]
    public sealed partial class ReWorldShell : MonoBehaviour
    {
        public enum Page { Home, Explore, Blueprints, Journal, Settings, World }
        public RealityBootstrap bootstrap;
        public WorldRuntime world;
        public AssetVisualRegistry art;
        public Sprite islandIllustration;

        public Page CurrentPage { get; private set; }
        private RectTransform safe,body,chrome,nav;
        private ScrollRect scroll;
        private Text headerMode,toast;
        private RawImage homeIsland;
        private Text homeIslandStatus;
        private Texture2D homeIslandTexture;
        private GameEngine homeIslandGame;
        private JToken homeIslandLayout;
        private long homeIslandRevision=-1;
        private Text homeVitality,homeLand,homeTask,homeGoals,homeMilestones;
        private readonly Text[] homeEssence=new Text[6];
        private static readonly string[] EssenceNames={"FLORA","AQUA","TERRA","SKY","LIFE","CULTURE"};
        private Rect lastSafe;
        private Vector2Int lastScreen;
        private float nextPoll,dialogWait;
        private long revision=-1;
        private string pendingGameCommand;
        private string saveState="";
        private string message="";
        private string deviceError="";
        private GameEngine debug;
        private bool waiting;
        private GameEngine Game=>debug??bootstrap?.Game;
        private IRealityProvider Provider=>debug==null?bootstrap?.Provider:null;
        private bool Ready=>Game!=null;
        private JObject snapshot;

        private void OnEnable()
        {
            EnsureCanvas();
            Navigate(Page.Home);
        }

        public void EnsureCanvas()
        {
            if(safe!=null)return;
            var canvas=GetComponent<Canvas>();
            canvas.renderMode=RenderMode.ScreenSpaceOverlay;canvas.sortingOrder=60;
            var scaler=GetComponent<CanvasScaler>();
            scaler.uiScaleMode=CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution=new Vector2(480,900);scaler.matchWidthOrHeight=.22f;
            safe=UiKit.Rect(transform,"Safe area");
            ApplySafeArea();
        }

        public void Navigate(Page target)
        {
            EnsureCanvas();
            if(CurrentPage!=target){CloseConfirmation();UnloadPhotos();}
            CurrentPage=target;
            // A height-based landscape scale leaves room for the scrollable builder tools.
            var scaler=GetComponent<CanvasScaler>();
            bool builder=target==Page.World;
            if(builder)worldToolsCollapsed=false;
            scaler.referenceResolution=builder?new Vector2(900,500):new Vector2(480,900);
            scaler.matchWidthOrHeight=builder?1f:.22f;
            if(Application.isPlaying)
            {
                world?.SetVisible(target==Page.World);
#if UNITY_ANDROID && !UNITY_EDITOR
                Screen.orientation=target==Page.World?ScreenOrientation.LandscapeLeft:ScreenOrientation.Portrait;
#endif
            }
            BuildPage();
            nextPoll=0;
            if(Application.isPlaying)Debug.Log("REWORLD WP08 PAGE "+target+" mode="+(debug==null?"NORMAL":"DEBUG"));
        }

        private void ApplySafeArea()
        {
            int width=Mathf.Max(Screen.width,1),height=Mathf.Max(Screen.height,1);
            var rect=Screen.safeArea;
            if(rect.width<=0||rect.height<=0)rect=new Rect(0,0,width,height);
            lastSafe=rect;lastScreen=new Vector2Int(width,height);
            UiKit.Anchor(safe,new Vector2(rect.xMin/width,rect.yMin/height),
                new Vector2(rect.xMax/width,rect.yMax/height),Vector2.zero,Vector2.zero);
        }

        private void BuildPage()
        {
            if(chrome!=null)Release(chrome.gameObject);
            homeIsland=null;homeIslandStatus=null;
            homeVitality=homeLand=homeTask=homeGoals=homeMilestones=null;
            Array.Clear(homeEssence,0,homeEssence.Length);
            map=null;exploreControls=null;exploreMetrics=null;worldStatus=null;worldChoice=null;mapCount=null;worldSide=null;
            exploreSignature=null;worldSignature=null;
            chrome=UiKit.Rect(safe,CurrentPage+" page");UiKit.Fill(chrome);
            if(CurrentPage==Page.World){BuildWorld();confirmation?.SetAsLastSibling();return;}

            var stack=UiKit.Stack(chrome,"App",0,0,UiKit.Paper);
            UiKit.Fill(stack);
            var header=UiKit.Row(stack,"App header",10,13,UiKit.Paper);UiKit.Element(header,62);
            var wordmark=UiKit.Label(header,"Re:World",26,UiKit.Ink,true);
            UiKit.Element(wordmark.rectTransform,-1,-1,-1,6);
            if(debug!=null)
            {
                headerMode=UiKit.Label(header,"DEBUG",12,UiKit.Warning,true,TextAnchor.MiddleCenter);
                UiKit.Element(headerMode.rectTransform,-1,52,0,0);
            }
            UiKit.Button(header,"Settings",()=>Navigate(Page.Settings),CurrentPage==Page.Settings,37,82);
            scroll=UiKit.Scroll(stack,out body);
            toast=UiKit.Label(stack,message,13,UiKit.Warning);
            toast.alignment=TextAnchor.MiddleCenter;
            UiKit.Element(toast.rectTransform,string.IsNullOrEmpty(message)?0:32);
            nav=UiKit.Row(stack,"Primary tabs",4,6,UiKit.Card);UiKit.Element(nav,62);
            Tab(Page.Home,"Home");Tab(Page.Explore,"Explore");Tab(Page.Blueprints,"Blueprints");Tab(Page.Journal,"Journal");
            switch(CurrentPage)
            {
                case Page.Home:BuildHome();break;
                case Page.Explore:BuildExplore();break;
                case Page.Blueprints:BuildBlueprints();break;
                case Page.Journal:BuildJournal();break;
                case Page.Settings:BuildSettings();break;
            }
            confirmation?.SetAsLastSibling();
        }

        private void Tab(Page page,string name) => UiKit.Tab(nav,name,(int)page,CurrentPage==page,()=>Navigate(page));

        private string Status(string key,string fallback) =>
            snapshot?.Value<string>(key)??fallback;

        private static void Release(GameObject go)
        {
            if(go==null)return;
            go.SetActive(false);
            if(Application.isPlaying)Destroy(go);else DestroyImmediate(go);
        }

        private static void Empty(Transform root)
        {
            for(int i=root.childCount-1;i>=0;i--)Release(root.GetChild(i).gameObject);
        }

        private void Say(string value)
        {
            message=value??"";
            if(toast!=null)
            {
                Set(toast,message);
                UiKit.Element(toast.rectTransform,string.IsNullOrEmpty(message)?0:32);
            }
        }

        private static void Set(Text label,string value)
        {
            if(label!=null&&label.text!=value)label.text=value;
        }

        private void Update()
        {
            if(safe==null)return;
            float delta=Time.unscaledDeltaTime;
            if(delta>0)smoothedFps=smoothedFps==0?1f/delta:Mathf.Lerp(smoothedFps,1f/delta,.06f);
            if(CurrentPage==Page.World) MeasureWorldFrames(delta);
            if(lastSafe!=Screen.safeArea || lastScreen.x!=Screen.width || lastScreen.y!=Screen.height)ApplySafeArea();
            if(Keyboard.current?.escapeKey.wasPressedThisFrame==true && Time.unscaledTime>=dialogWait)
            {
                if(confirmation!=null)CloseConfirmation();
                else if(CurrentPage!=Page.Home)Navigate(Page.Home);
            }
            if(Time.unscaledTime<nextPoll)return;
            nextPoll=Time.unscaledTime+.50f;
            debug?.Tick();
            if(debugSavePending && debug?.SaveStatus!="PENDING")
            {
                debugSavePending=false;
                Say(Friendly(debug?.SaveStatus));
            }
            if(world?.Controller!=null && world.Visible!=(CurrentPage==Page.World))
                world.SetVisible(CurrentPage==Page.World);
            if(pendingGameCommand!=null && Game?.LastCommandId==pendingGameCommand)
            {
                Say(Game.LastCommandResult.Code=="OK"?"Saved":Friendly(Game.LastCommandResult.Code));
                pendingGameCommand=null;
            }
            string bootError=bootstrap?.GameStartupError??world?.StartupError;
            if(!string.IsNullOrEmpty(bootError)&&bootError!=deviceError){deviceError=bootError;Say(bootError);}
            if(Game!=null && (Game.Revision!=revision||Game.SaveStatus!=saveState))
            {
                revision=Game.Revision;saveState=Game.SaveStatus;snapshot=Game.Snapshot();
                if(CurrentPage==Page.Blueprints || CurrentPage==Page.Journal) RefreshScrollingPage();
            }
            PollNative();
            switch(CurrentPage)
            {
                case Page.Home:RefreshHome();break;
                case Page.Explore:RefreshExplore();break;
                case Page.World:RefreshWorld();break;
            }
        }

        private void OnApplicationPause(bool paused)
        {
            if(CurrentPage==Page.World) ResetWorldSample();
            if(paused)return;
            nextPoll=0;
            ReadLocationPermissionOnReturn();
        }

        private void RefreshScrollingPage()
        {
            var current=scroll;
            float position=current==null?1:current.verticalNormalizedPosition;
            BuildPage();
            Canvas.ForceUpdateCanvases();
            if(scroll!=null)scroll.verticalNormalizedPosition=position;
        }

        private RectTransform Section(string title)
        {
            var card=UiKit.Stack(body,title,9,15,UiKit.Card);
            UiKit.Label(card,title,19,UiKit.Ink,true);
            return card;
        }

        private void BuildHome()
        {
            var heading=UiKit.Row(body,"Island heading");
            var title=UiKit.Label(heading,"Your island",33,UiKit.Ink,true);
            UiKit.Element(title.rectTransform,-1,-1,-1,4);
            UiKit.Button(heading,"Inventory",()=>{toolTab=1;Navigate(Page.World);},false,37,91);

            var hero=UiKit.Rect(body,"Island preview");
            UiKit.Element(hero,232);
            UiKit.Surface(hero,UiKit.Illustration,true,false);
            var image=UiKit.Rect(hero,"Saved island image");
            UiKit.Fill(image);
            homeIsland=image.gameObject.AddComponent<RawImage>();
            homeIsland.raycastTarget=false;
            homeIsland.enabled=false;
            homeIslandStatus=UiKit.Label(hero,"Loading your island…",14,UiKit.Muted,false,TextAnchor.MiddleCenter);
            UiKit.Fill(homeIslandStatus.rectTransform);
            var actions=UiKit.Row(body,"Start or build",8);
            var explore=UiKit.Button(actions,"Start exploration",()=>Navigate(Page.Explore),true,48);
            UiKit.Element((RectTransform)explore.transform,48,143,-1,2);
            UiKit.Button(actions,"Build island",()=>{toolTab=0;Navigate(Page.World);},false,48,106);

            var supplies=Section("Resources");
            var wallets=UiKit.Row(supplies,"Vitality and land",8);
            homeVitality=Wallet(wallets,"VITALITY","Vitality");
            homeLand=Wallet(wallets,"LAND","Land");
            var materials=UiKit.Row(supplies,"Essence balance",5);
            for(int i=0;i<EssenceNames.Length;i++)
            {
                string name=EssenceNames[i];
                var chip=UiKit.Stack(materials,name,2,3);
                UiKit.Element(chip,-1,0,0,1);
                var placement=chip.GetComponent<VerticalLayoutGroup>();
                placement.childAlignment=TextAnchor.MiddleCenter;
                placement.childForceExpandWidth=false;
                var glyph=art?.FindIcon(name);
                if(glyph!=null)UiKit.Sprite(chip,glyph,24,24);
                homeEssence[i]=UiKit.Label(chip,"—",14,UiKit.Ink,true,TextAnchor.MiddleCenter);
                UiKit.Label(chip,Title(name),11,UiKit.Muted,false,TextAnchor.MiddleCenter);
            }
            var daily=Section("Daily tasks");
            homeTask=UiKit.Label(daily,"",14,UiKit.Muted);
            homeMilestones=UiKit.Label(daily,"",12,UiKit.Green,true);
            homeGoals=UiKit.Label(Section("Pinned blueprints"),"",14,UiKit.Muted);
            RefreshHome();
        }

        private Text Wallet(Transform parent,string icon,string title)
        {
            var tile=UiKit.Row(parent,title,8,9,UiKit.Soft);
            UiKit.Element(tile,53,0,0,1);
            var sprite=art?.FindIcon(icon);
            if(sprite!=null)UiKit.Sprite(tile,sprite,25,25);
            var amount=UiKit.Stack(tile,title+" value",0);
            UiKit.Label(amount,title,11,UiKit.Muted);
            return UiKit.Label(amount,"—",20,UiKit.Ink,true);
        }

        // Render the committed layout once and reuse its image across page visits.
        private void RefreshHomeIsland()
        {
            if(!Application.isPlaying || homeIsland==null || snapshot?["world"]==null ||
                world?.Controller==null || world.Game!=Game) return;
            if(homeIslandGame!=Game || homeIslandRevision!=Game.Revision)
            {
                var layout=snapshot["world"];
                if(homeIslandGame!=Game || !JToken.DeepEquals(homeIslandLayout,layout))
                {
                    if(homeIslandTexture==null)
                        homeIslandTexture=new Texture2D(480,255,TextureFormat.RGB24,false) {name="Saved island preview"};
                    IslandThumbnail.Render(homeIslandTexture,WorldLayout.From((JObject)layout),art);
                    homeIslandLayout=layout;
                }
                homeIslandGame=Game;
                homeIslandRevision=Game.Revision;
            }
            homeIsland.texture=homeIslandTexture;
            homeIsland.enabled=true;
            homeIslandStatus.gameObject.SetActive(false);
        }

        private void RefreshHome()
        {
            RefreshHomeIsland();
            if(snapshot==null)return;
            var resources=snapshot["balance"];
            Set(homeVitality,resources?.Value<long>("vitality").ToString()??"—");
            Set(homeLand,resources?.Value<long>("land").ToString()??"—");
            for(int i=0;i<EssenceNames.Length;i++)
                Set(homeEssence[i],resources?["essence"]?.Value<long>(EssenceNames[i]).ToString()??"—");
            string date=Status("gameDate","");
            var task=snapshot["dailyTasks"]?[date];
            int seconds=task?.Value<int?>("activeSeconds")??0;
            int photos=task?.Value<int?>("uniqueDiscoveries")??0;
            int regions=task?.Value<int?>("newRegions")??0;
            var done=task?["completed"]?.Values<string>()?.ToArray()??Array.Empty<string>();
            string Mark(string key) => done.Contains(key)?" ✓":"";
            Set(homeTask,$"{seconds/60} min {seconds%60:00} s active\n{photos} unique discoveries · {regions} new cells");
            Set(homeMilestones,$"5 min{Mark("active_5")}     15 min{Mark("active_15")}     30 min{Mark("active_30")}");
            var pins=snapshot["pinnedBlueprintIds"]?.Values<string>()?.Select(DisplayAsset).ToArray()??Array.Empty<string>();
            Set(homeGoals,pins.Length==0?"Pin a goal from Blueprints.":string.Join("\n",pins));
        }

        private string BalanceText()
        {
            var value=snapshot?["balance"];
            if(value==null)return "Waiting for the save";
            var materials=value["essence"] as JObject;
            return $"{value.Value<long>("vitality")} Vitality   ·   {value.Value<long>("land")} Land"+
                (materials==null?"":"\n"+string.Join("   ",materials.Properties().Select(x=>$"{x.Value} {Title(x.Name)}")));
        }

        private string DisplayAsset(string id) => world?.Catalog?.DescribeAsset(id)?.Value<string>("name")??Title(id);

        private static string Title(string value)
        {
            if(string.IsNullOrEmpty(value))return "";
            return string.Join(" ",value.Split(new[]{'_',' '},StringSplitOptions.RemoveEmptyEntries)
                .Select(word=>char.ToUpperInvariant(word[0])+word.Substring(1).ToLowerInvariant()));
        }

        private void OnDestroy()
        {
            if(homeIslandTexture!=null)Destroy(homeIslandTexture);
            CloseConfirmation();
            UnloadPhotos();
            debug?.Dispose();
        }
    }
}
