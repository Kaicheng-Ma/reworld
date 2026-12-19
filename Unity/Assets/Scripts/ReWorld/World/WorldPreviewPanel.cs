#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace ReWorld.World
{
    /// <summary>Small DEBUG-only test controls. The main game leaves player UI to WP08.</summary>
    public sealed class WorldPreviewPanel : MonoBehaviour
    {
        public WorldRuntime world;
        private GUIStyle text,heading,button,box;
        private int category,index;
        private long revision=-1;
        private JToken balance,inventory;
        private string message="";
        private static float Scale => Mathf.Max(1,Screen.height/530f);
        private static float PanelWidth => Mathf.Clamp(Screen.width/Scale*.30f,210,285);
        private static string[] ground={"GRASS","SOIL","SAND","ROCK","WATER"};

        private void Start()
        {
            world.input.BlocksPointer=p=>p.x/Scale<PanelWidth+18;
        }

        private void OnGUI()
        {
            if(text==null)
            {
                text=new GUIStyle(GUI.skin.label){fontSize=13,wordWrap=true};
                text.normal.textColor=new Color(.17f,.23f,.18f);
                heading=new GUIStyle(text){fontSize=20,fontStyle=FontStyle.Bold};
                button=new GUIStyle(GUI.skin.button){fontSize=13};
                box=new GUIStyle(GUI.skin.box);
                var paper=new Texture2D(1,1);
                paper.SetPixel(0,0,new Color(.955f,.938f,.89f,.94f));paper.Apply();
                box.normal.background=paper;
            }
            var prior=GUI.matrix;
            GUI.matrix=Matrix4x4.Scale(Vector3.one*Scale);
            try{Draw();}
            finally{GUI.matrix=prior;}
        }

        private void Draw()
        {
            float width=PanelWidth;
            GUI.Box(new Rect(10,10,width,Screen.height/Scale-20),GUIContent.none,box);
            GUILayout.BeginArea(new Rect(22,19,width-24,Screen.height/Scale-38));
            try
            {
                GUILayout.Label("DEBUG · World builder",heading);
                if(world.Controller==null)
                {
                    GUILayout.Label(world.StartupError??"Loading sandbox…",text);
                    return;
                }
                var controls=world.Controller;
                if(world.Game.Revision!=revision)
                {
                    revision=world.Game.Revision;
                    var state=world.Game.Snapshot();
                    balance=state["balance"];inventory=state["inventory"];
                }
                GUILayout.Label($"Vitality {balance.Value<long>("vitality")}   Land {balance.Value<long>("land")}",text);
                GUILayout.Label($"Buildable tiles {controls.Layout?.Tiles.Count ?? 0}",text);
                if(world.IsSelfTest){GUILayout.Label("Running device checks",text);return;}
                GUILayout.BeginHorizontal();
                Tab("Build",0);Tab("Inventory",1);Tab("Land",2);
                GUILayout.EndHorizontal();
                if(category<2) DrawCatalog(controls);
                else
                {
                    if(Button("Expand one tile")) controls.SelectExpand();
                    GUILayout.BeginHorizontal();
                    foreach(var kind in ground)
                        if(Button(kind)) controls.SelectTerrain(kind);
                    GUILayout.EndHorizontal();
                }
                GUILayout.Space(4);
                if(controls.Selection!=null && controls.Layout.Placements.TryGetValue(controls.Selection,out var selected))
                {
                    GUILayout.Label(world.Catalog.DescribeAsset(selected.AssetId).Value<string>("name")+" selected",text);
                    GUILayout.BeginHorizontal();
                    if(Button("Move"))controls.SelectMove(selected.Id);
                    if(Button("Rotate"))controls.SelectRotation(selected.Id);
                    if(Button("Store"))controls.SelectRemove(selected.Id);
                    GUILayout.EndHorizontal();
                }
                if(controls.Tool!=null)
                {
                    GUILayout.Label(controls.Tool=="REMOVE"?"Store this item in inventory.":"Tap a tile to preview.",text);
                    if(controls.Tool=="BUILD"||controls.Tool=="REDEPLOY"||controls.Tool=="ROTATE")
                        if(Button("Rotate preview")) controls.RotatePreview();
                    GUILayout.BeginHorizontal();
                    bool enabled=GUI.enabled;
                    GUI.enabled=controls.CanConfirm;
                    if(Button("Confirm")) controls.Confirm();
                    GUI.enabled=enabled&&!controls.IsWorking;
                    if(Button("Cancel")) controls.Cancel();
                    GUI.enabled=enabled;
                    GUILayout.EndHorizontal();
                }
                GUILayout.Label(Describe(controls.Feedback),text);
                GUILayout.Label("Habitats\n"+(controls.Habitats.Count==0?"None":
                    string.Join("\n",controls.Habitats.Select(region=>region.RuleId.Replace('_',' ')).Distinct())),text);
                GUILayout.Label(message,text);
            }
            finally {GUILayout.EndArea();}
        }

        private void DrawCatalog(WorldController controls)
        {
            var all=world.registry.assets.Where(entry=>category==0||(inventory.Value<int?>(entry.assetId)??0)>0).ToArray();
            if(all.Length==0){GUILayout.Label("Inventory is empty.",text);return;}
            index=Mathf.Clamp(index,0,all.Length-1);
            GUILayout.BeginHorizontal();
            if(Button("‹"))index=(index+all.Length-1)%all.Length;
            GUILayout.Label($"{index+1} / {all.Length}",text);
            if(Button("›"))index=(index+1)%all.Length;
            GUILayout.EndHorizontal();
            var item=all[index];
            var spec=world.Catalog.DescribeAsset(item.assetId);
            if(item.thumbnail!=null)
            {
                var rect=GUILayoutUtility.GetRect(76,76,GUILayout.ExpandWidth(true));
                GUI.DrawTexture(rect,item.thumbnail.texture,ScaleMode.ScaleToFit);
            }
            GUILayout.Label(spec.Value<string>("name"),heading);
            var price=spec["cost"];
            if(category==0)
                GUILayout.Label(price.Value<int?>("vitality")+" Vitality · "+
                    string.Join(" · ",((JObject)price["essence"]).Properties().Select(entry=>entry.Value+" "+entry.Name)),text);
            else GUILayout.Label($"{inventory.Value<int?>(item.assetId)??0} stored",text);
            if(Button(category==0?"Select for build":"Select from inventory")) controls.SelectAsset(item.assetId,category==1);
        }

        private void Tab(string label,int indexOfTab)
        {
            if(Button(label)){category=indexOfTab;index=0;}
        }
        private bool Button(string label)=>GUILayout.Button(label,button,GUILayout.MinHeight(29));

        private static string Describe(string value) => value switch
        {
            "PENDING"=>"Saving…",
            "OK"=>"Saved.",
            "OCCUPIED"=>"That space is occupied.",
            "LAND_LOCKED"=>"Expand to that tile first.",
            "NO_ADJACENT_LAND"=>"Expand next to an existing tile.",
            "INSUFFICIENT_RESOURCES"=>"Insufficient resources.",
            "INCOMPATIBLE_TERRAIN"=>"This item cannot be placed on that terrain.",
            "OUT_OF_BOUNDS"=>"Outside the island boundary.",
            "BLUEPRINT_LOCKED"=>"Unlock the blueprint first.",
            "NO_CHANGE"=>"Nothing to change.",
            _=>value
        };
    }
}
#endif
