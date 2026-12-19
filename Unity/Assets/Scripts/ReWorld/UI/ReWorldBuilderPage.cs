using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using ReWorld.Art;
using ReWorld.World;
using UnityEngine;
using UnityEngine.UI;

namespace ReWorld.UI
{
    public sealed partial class ReWorldShell
    {
        private RectTransform worldSide,worldChoice;
        private bool worldToolsCollapsed;
        private Text worldStatus,worldBalances;
        private string worldSignature;
        private int toolTab, assetIndex;
        private readonly List<float> worldFrameTimes=new List<float>(512);
        private float worldWarmupUntil,worldSampleSeconds;
        private long worldSampleRevision;
        private bool worldSampleComplete;
        private Vector2Int worldSampleSize;
        private static readonly string[] Ground={"GRASS","SOIL","SAND","ROCK","WATER"};

        private void BuildWorld()
        {
            ResetWorldSample();
            worldSide=UiKit.Stack(chrome,"Builder tools",7,10,UiKit.Card);
            float railWidth=worldToolsCollapsed?86:281;
            UiKit.Anchor(worldSide,new Vector2(0,0),new Vector2(0,1),new Vector2(0,0),new Vector2(railWidth,0));
            if(worldToolsCollapsed)
            {
                UiKit.Button(worldSide,"Tools",ToggleWorldTools,true,44);
                UiKit.Button(worldSide,"Home",()=>Navigate(Page.Home),false,42);
                if(debug!=null)UiKit.Label(worldSide,"DEBUG",12,UiKit.Warning,true,TextAnchor.MiddleCenter);
                return;
            }
            var top=UiKit.Row(worldSide,"Return from island",6);UiKit.Element(top,44);
            UiKit.Button(top,"Home",()=>Navigate(Page.Home),false,40,61);
            var title=UiKit.Label(top,debug==null?"Island":"DEBUG",17,debug==null?UiKit.Ink:UiKit.Warning,true,TextAnchor.MiddleCenter);
            UiKit.Element(title.rectTransform,-1,52,-1,1);
            UiKit.Button(top,"Hide",ToggleWorldTools,false,40,55);
            worldBalances=UiKit.Label(worldSide,"Loading the island…",13,UiKit.Muted);
            var tabs=UiKit.Row(worldSide,"Builder sections",4);UiKit.Element(tabs,37);
            ChangeTab(tabs,"Build",0);ChangeTab(tabs,"Inventory",1);ChangeTab(tabs,"Land",2);
            var builderScroll=UiKit.Scroll(worldSide,out worldChoice,8,8);
            builderScroll.scrollSensitivity=24;
            worldStatus=UiKit.Label(worldSide,"",14,UiKit.Warning,true);
            UiKit.Element(worldStatus.rectTransform,34);
            RefreshWorld();
        }

        // Rebuild the rail only. The existing builder controller retains the selected tool and draft.
        private void ToggleWorldTools()
        {
            worldToolsCollapsed=!worldToolsCollapsed;
            BuildPage();
            Debug.Log($"REWORLD WP09 TOOLS collapsed={worldToolsCollapsed}");
        }

        // Wait for scene entry and measure a stable world revision. A pause or resize starts a new sample.
        private void ResetWorldSample()
        {
            worldFrameTimes.Clear();
            worldWarmupUntil=Time.unscaledTime+2f;
            worldSampleSeconds=0f;
            worldSampleRevision=Game?.Revision??-1;
            worldSampleSize=new Vector2Int(Screen.width,Screen.height);
            worldSampleComplete=false;
        }

        private void MeasureWorldFrames(float delta)
        {
            var layout=world?.Controller?.Layout;
            if(layout==null || !world.Visible || Game==null)return;
            if(worldSampleRevision!=Game.Revision ||
                worldSampleSize.x!=Screen.width || worldSampleSize.y!=Screen.height)
                ResetWorldSample();
            if(worldSampleComplete || delta<=0f || Time.unscaledTime<worldWarmupUntil)return;

            worldFrameTimes.Add(delta);
            worldSampleSeconds+=delta;
            if(worldSampleSeconds<6f)return;
            worldFrameTimes.Sort();
            int frames=worldFrameTimes.Count;
            float p95=worldFrameTimes[Mathf.CeilToInt(frames*.95f)-1]*1000f;
            float p99=worldFrameTimes[Mathf.CeilToInt(frames*.99f)-1]*1000f;
            string sample=System.FormattableString.Invariant(
                $"REWORLD WP09 PERF World mode={Game.Mode} tiles={layout.Tiles.Count} placements={layout.Placements.Count} frames={frames} seconds={worldSampleSeconds:F2} fps={frames/worldSampleSeconds:F2} p95_ms={p95:F2} p99_ms={p99:F2}");
            Debug.Log(sample);
            worldSampleComplete=true;
        }

        private void LateUpdate()
        {
            if(worldSide==null || world?.islandCamera==null)return;
            // Fit the camera to the usable space beside the tools after orientation and layout settle.
            var screen=new Vector2(Screen.width,Screen.height);
            var edge=RectTransformUtility.WorldToScreenPoint(null,worldSide.TransformPoint(worldSide.rect.max));
            var viewport=BuilderViewport(lastSafe,screen,edge.x);
            var camera=world.islandCamera;
            if(camera.rect!=viewport || viewportScreen!=screen)
            {
                camera.rect=viewport;
                camera.aspect=viewport.width*screen.x/(viewport.height*screen.y);
                viewportScreen=screen;
            }
        }

        private Vector2 viewportScreen;

        // During a resize the tools may still occupy the old layout for one frame.
        public static Rect BuilderViewport(Rect safeArea,Vector2 screen,float toolEdge)
        {
            if(screen.x<=0 || screen.y<=0)return new Rect(0,0,1,1);
            float right=Mathf.Clamp(safeArea.xMax/screen.x,.1f,1f);
            float left=Mathf.Clamp(toolEdge/screen.x,0,right-.1f);
            float bottom=Mathf.Clamp01(safeArea.yMin/screen.y);
            float top=Mathf.Clamp01(safeArea.yMax/screen.y);
            return top>bottom?Rect.MinMaxRect(left,bottom,right,top):new Rect(0,0,1,1);
        }

        private void ChangeTab(Transform parent,string label,int next)=>
            UiKit.Button(parent,label,()=>{if(toolTab==next)return;toolTab=next;assetIndex=0;BuildPage();},toolTab==next,36);

        private void RefreshWorld()
        {
            if(worldChoice==null)return;
            var current=world?.Controller;
            Set(worldBalances,BalanceText());
            if(current==null)
            {
                Set(worldStatus,deviceError.Length==0?"Loading the island…":deviceError);
                return;
            }
            Set(worldStatus,Friendly(current.Feedback));
            string tools=$"{toolTab}|{assetIndex}|{current.Selection}|{current.Tool}|{current.CanConfirm}|{current.IsWorking}|"+
                $"{current.PreviewCode}|{revision}|{current.Habitats.Count}";
            if(tools==worldSignature)return;
            worldSignature=tools;
            Empty(worldChoice);
            if(toolTab==2)
            {
                UiKit.Label(worldChoice,"Land & terrain",18,UiKit.Ink,true);
                UiKit.Button(worldChoice,"Expand by one tile",current.SelectExpand,true);
                foreach(var terrain in Ground)
                {
                    string value=terrain;
                    UiKit.Button(worldChoice,Title(value),()=>current.SelectTerrain(value),false,35);
                }
            }
            else
            {
                bool stored=toolTab==1;
                var inventory=snapshot?["inventory"];
                var items=art?.assets.Where(item=>!stored || (inventory?.Value<int?>(item.assetId)??0)>0).ToArray();
                if(items?.Length>0)
                {
                    assetIndex=Mathf.Clamp(assetIndex,0,items.Length-1);
                    var item=items[assetIndex];
                    var definition=Game?.DescribeBlueprint(item.assetId);
                    var select=UiKit.Row(worldChoice,"Asset selector",6);
                    UiKit.Button(select,"‹",()=>{assetIndex=(assetIndex+items.Length-1)%items.Length;RefreshWorld();},false,32,31);
                    var index=UiKit.Label(select,$"{assetIndex+1} / {items.Length}",13,UiKit.Muted,true,TextAnchor.MiddleCenter);
                    UiKit.Element(index.rectTransform,-1,52);
                    UiKit.Button(select,"›",()=>{assetIndex=(assetIndex+1)%items.Length;RefreshWorld();},false,32,31);
                    if(item.thumbnail!=null)UiKit.Sprite(worldChoice,item.thumbnail,77);
                    UiKit.Label(worldChoice,DisplayAsset(item.assetId),18,UiKit.Ink,true);
                    UiKit.Label(worldChoice,stored?$"{inventory.Value<int>(item.assetId)} in inventory":
                        $"{CostText(definition?["asset"]?["cost"])} · {Title(definition?.Value<string>("status"))}",13,UiKit.Muted);
                    UiKit.Button(worldChoice,stored?"Choose from inventory":"Select for build",()=>current.SelectAsset(item.assetId,stored),true,37);
                }
                else UiKit.Label(worldChoice,stored?"Your inventory is empty.":"The asset catalog is loading.",14,UiKit.Muted);
            }
            if(current.Selection!=null && current.Layout.Placements.TryGetValue(current.Selection,out var selected))
            {
                UiKit.Label(worldChoice,DisplayAsset(selected.AssetId)+" selected",14,UiKit.Green,true);
                var row=UiKit.Row(worldChoice,"Edit selection",4);
                UiKit.Button(row,"Move",()=>current.SelectMove(selected.Id),false,34);
                UiKit.Button(row,"Rotate",()=>current.SelectRotation(selected.Id),false,34);
                UiKit.Button(worldChoice,"Store item",()=>current.SelectRemove(selected.Id),false,34);
            }
            if(current.Tool!=null)
            {
                UiKit.Label(worldChoice,current.Tool=="REMOVE"?"Confirm to put this item in inventory.":"Tap a tile to preview.",13,UiKit.Muted);
                if(current.Tool=="BUILD" || current.Tool=="REDEPLOY" || current.Tool=="ROTATE")
                    UiKit.Button(worldChoice,"Rotate preview",current.RotatePreview,false,33);
                var row=UiKit.Row(worldChoice,"Placement decision",5);
                ActionConfirm(row,current);
                UiKit.Button(row,"Cancel",()=>current.Cancel(),false,38).interactable=!current.IsWorking;
            }
            if(current.Habitats.Count>0)
                UiKit.Label(worldChoice,string.Join("\n",current.Habitats.Select(region=>Title(region.RuleId)).Distinct()),12,UiKit.Green,true);
        }

        private static void ActionConfirm(RectTransform row,WorldController current)
        {
            var button=UiKit.Button(row,current.IsWorking?"Saving…":"Confirm",()=>current.Confirm(),true,38);
            button.interactable=current.CanConfirm;
        }
    }
}
