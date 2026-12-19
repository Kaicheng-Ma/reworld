using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;
using ReWorld.Art;
using ReWorld.Contracts;
using ReWorld.Game;
using ReWorld.World;
using UnityEngine;
using Debug=UnityEngine.Debug;
using Object=UnityEngine.Object;

namespace ReWorld.Editor
{
    /// <summary>Deterministic integration tests against real WP05 writes and WP06 prefabs.</summary>
    internal static class WorldVerification
    {
        internal static void Run(GameCatalog catalog,AssetVisualRegistry art,Shader shader)
        {
            var port=new SandboxWorldPort(catalog,art);
            string folder=Path.Combine(Path.GetFullPath("Temp"),"WP07-Checks",Guid.NewGuid().ToString("N"));
            var root=new GameObject("WP07 test visuals");
            try
            {
                var view=root.AddComponent<WorldView>();view.Configure(art,shader);
                using(var game=GameEngine.OpenDebug(catalog,folder))
                {
                    game.WorldPort=port;
                    Require(game.Snapshot()["world"]["tiles"].Count()==16,"initial island");
                    string tree=Guid.NewGuid().ToString("D");
                    JObject placement=Place("broadleaf_tree",0,0);
                    Submit("BUILD",placement,"BLUEPRINT_LOCKED");
                    Setup(game,game.UnlockDebugBlueprint("broadleaf_tree"));
                    Submit("BUILD",placement,"INSUFFICIENT_RESOURCES");
                    Setup(game,game.UnlockDebugBlueprint());
                    Setup(game,game.SetDebugResources(240,14,null,30));

                    long before=game.Revision;
                    var preview=new GameCommand(tree,"BUILD",before,placement);
                    Require(game.PreviewWorld(preview).Code=="OK" &&
                        game.Revision==before && game.Snapshot()["world"]["placements"].Count()==0,"preview is pure");
                    Submit("BUILD",placement,id:tree);
                    Require(game.Snapshot()["balance"].Value<long>("vitality")==232 &&
                        game.Snapshot()["balance"]["essence"].Value<long>("FLORA")==28,"price once");
                    Submit("BUILD",Place("pine_tree",0,0),"OCCUPIED");
                    Submit("MOVE",new JObject {["placementId"]=tree,["x"]=0,["z"]=2});
                    Submit("MOVE",new JObject {["placementId"]=tree,["x"]=0,["z"]=0});
                    Require(game.Snapshot()["balance"].Value<long>("vitality")==232,"moving a visual is free");
                    Submit("BUILD",Place("broadleaf_tree",10,0),"OUT_OF_BOUNDS");
                    Submit("BUILD",Place("broadleaf_tree",5,0),"LAND_LOCKED");
                    Submit("EXPAND",Tile(8,8),"NO_ADJACENT_LAND");
                    Submit("EXPAND",Tile(4,1));
                    long left=game.Snapshot()["balance"].Value<long>("land");
                    Require(left==10,"land expansion charge");
                    Submit("TERRAFORM",Tile(4,1,"WATER"));
                    Submit("BUILD",Place("pine_tree",4,1),"INCOMPATIBLE_TERRAIN");
                    Submit("TERRAFORM",Tile(4,1,"WATER"),"NO_CHANGE");
                    Submit("TERRAFORM",Tile(0,0,"SAND"),"OCCUPIED");
                    Submit("TERRAFORM",Tile(4,1,"GRASS"));
                    Require(game.Snapshot()["balance"].Value<long>("land")==7,"target terrain cost and free grass");
                    Submit("TERRAFORM",Tile(4,1,"ROCK"));
                    Require(game.Snapshot()["balance"].Value<long>("land")==5,"rock cost");
                    Debug.Log("REWORLD WP07 PASS T13: purchase, overlap, locked land, neighbor expansion, terrain, and cancellation");

                    string falls=Guid.NewGuid().ToString("D");
                    Submit("BUILD",Place("emerald_falls",2,2),id:falls);
                    Submit("ROTATE",new JObject {["placementId"]=falls,["quarterTurns"]=1});
                    Submit("MOVE",new JObject {["placementId"]=falls,["x"]=3,["z"]=2},"LAND_LOCKED");
                    var asymmetric=new Vector2Int(2,1);
                    var expected=new[]{new Vector3(3,0,4),new Vector3(3,0,5),new Vector3(4,0,4),new Vector3(3,0,4)};
                    for(int turn=0;turn<4;turn++)
                    {
                        Require((WorldLayout.VisualOrigin(new Vector2Int(3,4),asymmetric,turn)-expected[turn]).sqrMagnitude<.001f,"visual rotation anchor");
                        var at=new PlacedAsset("synthetic","rectangle",new Vector2Int(3,4),turn);
                        var cells=WorldLayout.Cells(at,asymmetric).ToArray();
                        Require(cells.Length==2 && cells.Min(c=>c.x)==3 && cells.Min(c=>c.y)==4,"asymmetric extent");
                    }
                    Draw();
                    Transform originalVisual=root.transform.Find("Placements").GetChild(0);
                    Submit("TERRAFORM",Tile(4,1,"SAND")); Draw();
                    Require(root.transform.Find("Placements").GetChild(0)==originalVisual,"unchanged placement instance survives diff");
                    root.SetActive(false);
                    Require(!originalVisual.gameObject.activeInHierarchy,"suspended renderer");
                    root.SetActive(true);
                    Debug.Log("REWORLD WP07 PASS T13/T18: anchored multi-tile rotation, diff rendering, and suspension");

                    string flower=Guid.NewGuid().ToString("D");
                    Submit("BUILD",Place("flower_bed",0,1));
                    Submit("BUILD",Place("flower_bed",1,0),id:flower);
                    Draw();
                    Require(view.LiveEffects==1 && game.Snapshot()["habitatAchievements"]["butterfly_habitat"]!=null,"atomic local habitat award");
                    long resources=game.Snapshot()["balance"].Value<long>("vitality");
                    Submit("REMOVE",new JObject {["placementId"]=flower});
                    Draw();
                    Require(view.LiveEffects==0 && game.Snapshot()["inventory"].Value<int>("flower_bed")==1 &&
                        game.Snapshot()["habitatAchievements"]["butterfly_habitat"]!=null,"active vs history");
                    Submit("REDEPLOY",Place("flower_bed",1,0));
                    Draw();
                    Require(view.LiveEffects==1 && game.Snapshot()["balance"].Value<long>("vitality")==resources &&
                        game.Snapshot()["inventory"]["flower_bed"]==null,"redeploy uses inventory exactly once");
                    Submit("REDEPLOY",Place("flower_bed",1,1),"NO_INVENTORY");
                    Submit("CANCEL",new JObject(),"NO_CHANGE");
                    Submit("RECORD_HABITAT",new JObject {["ruleId"]="winter_habitat"},"HABITAT_INACTIVE");

                    string Submit(string type,JObject payload,string expected="PENDING",string id=null)
                    {
                        id??=Guid.NewGuid().ToString("D");
                        var result=game.Submit(new GameCommand(id,type,game.Revision,payload));
                        Require(result.Code==expected,type+": "+result.Code+" expected "+expected);
                        if(expected=="PENDING")
                        {
                            Drain(game);
                            Require(game.LastCommandId==id && game.LastCommandResult.Code=="OK",type+" failed durable commit");
                        }
                        return id;
                    }
                    void Draw()
                    {
                        var state=WorldLayout.From((JObject)game.Snapshot()["world"]);
                        view.Sync(state,port.Habitats.Visible(port.Habitats.Qualified(state),art));
                    }
                }

                using(var restored=Reopen(catalog,folder))
                {
                    var state=restored.Snapshot();
                    var layout=WorldLayout.From((JObject)state["world"]);
                    Require(layout.Tiles.Count==17 && layout.Tiles[new Vector2Int(4,1)]=="SAND" &&
                        layout.Placements.Values.Any(x=>x.AssetId=="emerald_falls" && x.Turns==1 && x.Anchor==new Vector2Int(2,2)) &&
                        state["habitatAchievements"]["butterfly_habitat"]!=null,"rotation, ground, and achievement reload");
                    Setup(restored,restored.PrepareStandaloneBuilder(6));
                    var expanded=restored.Snapshot();
                    Require(expanded["world"]["tiles"].Count()==36 &&
                        expanded["world"]["tiles"].Value<string>("4:1")=="SAND" &&
                        JToken.DeepEquals(state["world"]["placements"],expanded["world"]["placements"]) &&
                        JToken.DeepEquals(state["balance"],expanded["balance"]) &&
                        JToken.DeepEquals(state["habitatAchievements"],expanded["habitatAchievements"]),
                        "builder upgrade only adds missing land");
                    Require(restored.PrepareStandaloneBuilder(6).Code=="NO_CHANGE","builder upgrade is idempotent");
                }
                using(var restored=Reopen(catalog,folder))
                    Require(restored.Snapshot()["world"]["tiles"].Count()==36,"larger builder island survived restart");
                Debug.Log("REWORLD WP07 PASS standalone builder upgrade: 36 tiles, old layout and balances retained");
                Debug.Log("REWORLD WP07 PASS T15: saved orientation, terrain, inventory and history reload");
                CheckHabitats(port,art);
                Debug.Log("REWORLD WP07 PASS T14: five habitat rules, range checks, overlap merge and bounded effects");
            }
            finally{Object.DestroyImmediate(root);}
        }

        private static void CheckHabitats(SandboxWorldPort port,AssetVisualRegistry art)
        {
            var test=new JObject();
            int id=0;
            void Add(string asset,int x,int z)
            {
                var entry=Place(asset,x,z);
                entry["quarterTurns"]=0;test[(++id).ToString()]=entry;
            }
            Add("flower_bed",1,1);Add("flower_bed",2,1);Add("broadleaf_tree",2,2);
            Add("garden_bench",0,1);Add("little_pond",3,2);
            Add("birdhouse",4,1);Add("pine_tree",4,2);
            Add("winter_lantern",8,8);Add("snowpine",7,8);Add("snowpine",7,9);Add("snowpine",8,9);
            var layout=WorldLayout.From(new JObject {["tiles"]=new JObject(),["placements"]=test});
            var qualified=port.Habitats.Qualified(layout);
            var visible=port.Habitats.Visible(qualified,art);
            Require(qualified.Select(x=>x.RuleId).Distinct().Count()==5,"five habitat types");
            Require(qualified.Count(x=>x.RuleId=="butterfly_habitat")==2 &&
                visible.Count(x=>x.RuleId=="butterfly_habitat")==1,"overlapping anchors merge");
            Require(visible.All(region=>region.ActivityBounds.min.x>=-.5f && region.ActivityBounds.max.x<=9.5f &&
                region.ActivityBounds.min.z>=-.5f && region.ActivityBounds.max.z<=9.5f),"bounded activity");
            test["11"]["x"]=4;test["11"]["z"]=8;
            var distant=WorldLayout.From(new JObject {["tiles"]=new JObject(),["placements"]=test.DeepClone()});
            Require(!port.Habitats.Qualified(distant).Any(x=>x.RuleId=="winter_habitat"),"distant snowpine is not a witness");
        }

        private static JObject Tile(int x,int z,string terrain=null)=>new JObject{["x"]=x,["z"]=z,["terrain"]=terrain};
        private static JObject Place(string asset,int x,int z)=>new JObject{["assetId"]=asset,["x"]=x,["z"]=z};

        private static void Setup(GameEngine game,CommandResult result)
        {
            Require(result.Code=="PENDING","debug setup accepted");Drain(game);
        }

        private static void Drain(GameEngine game)
        {
            var timeout=Stopwatch.StartNew();
            while(game.SaveStatus=="PENDING")
            {
                game.Tick();
                if(timeout.ElapsedMilliseconds>5000)throw new InvalidOperationException("Save timeout.");
                Thread.Sleep(3);
            }
            Require(game.SaveStatus=="SAVED","game save");
        }

        private static GameEngine Reopen(GameCatalog catalog,string folder)
        {
            var timeout=Stopwatch.StartNew();
            for(;;)
            {
                try{return GameEngine.OpenDebug(catalog,folder);}
                catch(InvalidOperationException) when(timeout.ElapsedMilliseconds<5000){Thread.Sleep(3);}
            }
        }

        private static void Require(bool passed,string reason)
        {
            if(!passed) throw new InvalidOperationException(reason);
        }
    }
}
