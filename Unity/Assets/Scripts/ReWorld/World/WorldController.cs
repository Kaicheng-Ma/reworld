using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using ReWorld.Art;
using ReWorld.Game;
using UnityEngine;

namespace ReWorld.World
{
    /// <summary>Controls selection and makes proposals; only WP05 owns committed state or costs.</summary>
    public sealed class WorldController
    {
        private readonly GameEngine engine;
        private readonly AssetVisualRegistry art;
        private readonly WorldView view;
        private readonly SandboxWorldPort port;
        private readonly int side;
        private long rendered=-1;
        private string pending,operation,assetId,placementId,terrain;
        private Vector2Int? aim;
        private int turns;
        private GameCommand candidate;
        public WorldLayout Layout { get; private set; }
        public IReadOnlyList<HabitatRegion> Habitats { get; private set; }=Array.Empty<HabitatRegion>();
        public string Selection { get; private set; }
        public string Feedback { get; private set; }="";
        public string PreviewCode { get; private set; }
        public string LastFinished { get; private set; }
        public bool IsWorking => pending!=null;
        public string Tool => operation;
        public bool CanConfirm => candidate!=null && PreviewCode=="OK" && !IsWorking;

        public WorldController(GameEngine engine,GameCatalog catalog,AssetVisualRegistry art,WorldView view)
        {
            this.engine=engine;this.art=art;this.view=view;
            side=catalog.MaxIslandSize;
            port=new SandboxWorldPort(catalog,art);
            engine.WorldPort=port;
        }

        public void Tick()
        {
            bool clear=false;
            if(pending!=null && engine.LastCommandId==pending)
            {
                LastFinished=engine.LastCommandResult.Code;
                Feedback=LastFinished;
                clear=LastFinished=="OK";
                pending=null;
            }
            bool changed=rendered!=engine.Revision;
            if(changed)
            {
                try
                {
                    var next=WorldLayout.From((JObject)engine.Snapshot()["world"]);
                    var habitats=port.Habitats.Visible(port.Habitats.Qualified(next),art);
                    view.Sync(next,habitats);
                    Layout=next;Habitats=habitats;
                    rendered=engine.Revision;
                    if(Selection!=null && !next.Placements.ContainsKey(Selection)) Selection=null;
                }
                catch(Exception error)
                {
                    Feedback="VISUAL_SYNC_FAILED";
                    if(rendered!=-2) Debug.LogError("ReWorld world: "+error.Message);
                    rendered=-2;
                    return; // Keep the saved revision available to retry rendering later.
                }
            }
            if(clear) Cancel(false);
            else if(changed && aim.HasValue) Preview(aim.Value,true);
        }

        public void SelectAsset(string id,bool fromInventory=false)
        {
            if(IsWorking) return;
            if(art.FindAsset(id)==null){Feedback="ASSET_UNAVAILABLE";return;}
            Start(fromInventory?"REDEPLOY":"BUILD");
            assetId=id;
        }

        public void SelectMove(string id)
        {
            if(IsWorking || Layout==null || id==null || !Layout.Placements.TryGetValue(id,out var placed)) return;
            Start("MOVE");
            placementId=id; assetId=placed.AssetId; turns=placed.Turns;
            Selection=id;
        }

        public void SelectRotation(string id)
        {
            if(IsWorking || Layout==null || id==null || !Layout.Placements.TryGetValue(id,out var placed)) return;
            Start("ROTATE");
            placementId=id; assetId=placed.AssetId; turns=(placed.Turns+1)%4;
            Selection=id;
            Preview(placed.Anchor);
        }

        public void SelectRemove(string id)
        {
            if(IsWorking || Layout==null || id==null || !Layout.Placements.TryGetValue(id,out var placed)) return;
            Start("REMOVE");
            placementId=id; assetId=placed.AssetId; turns=placed.Turns;
            Selection=id;
            Preview(placed.Anchor);
        }

        public void SelectExpand()
        {
            if(!IsWorking) Start("EXPAND");
        }

        public void SelectTerrain(string value)
        {
            if(IsWorking) return;
            Start("TERRAFORM"); terrain=value;
        }

        private void Start(string tool)
        {
            Cancel();
            operation=tool;
        }

        public void SelectTile(Vector2Int tile)
        {
            if(IsWorking || Layout==null) return;
            if(operation!=null){Preview(tile);return;}
            Selection=Layout.At(tile,art);
            view.Preview(new[]{tile},true,null);
        }

        public void RotatePreview()
        {
            if(IsWorking || (operation!="BUILD" && operation!="REDEPLOY" && operation!="ROTATE")) return;
            turns=(turns+1)%4;
            if(aim.HasValue) Preview(aim.Value,true);
        }

        public void Preview(Vector2Int tile,bool force=false)
        {
            if(IsWorking || operation==null || Layout==null || (!force && aim==tile)) return;
            if((operation=="ROTATE" || operation=="REMOVE") && placementId!=null && Layout.Placements.TryGetValue(placementId,out var original))
                tile=original.Anchor;

            aim=tile;
            var args=new JObject {["x"]=tile.x,["z"]=tile.y};
            if(assetId!=null) args["assetId"]=assetId;
            if(placementId!=null) args["placementId"]=placementId;
            if(terrain!=null) args["terrain"]=terrain;
            args["quarterTurns"]=turns;
            candidate=new GameCommand(Guid.NewGuid().ToString("D"),operation,engine.Revision,args);
            PreviewCode=engine.PreviewWorld(candidate).Code;
            Feedback=PreviewCode=="OK"?"Ready to confirm":PreviewCode;
            var ghost=assetId==null ? (PlacedAsset?)null : new PlacedAsset(candidate.CommandId,assetId,tile,turns);
            var footprint=ghost.HasValue ? WorldLayout.Cells(ghost.Value,art.FindAsset(assetId).footprint) : new[]{tile};
            view.Preview(footprint.Where(cell=>cell.x>=-1&&cell.y>=-1&&cell.x<=side&&cell.y<=side),PreviewCode=="OK",
                operation=="REMOVE" || tile.x < -1 || tile.y < -1 || tile.x > side || tile.y > side ? null : ghost);
        }

        public CommandResult Confirm()
        {
            if(!CanConfirm) return null;
            var result=engine.Submit(candidate);
            if(result.Code=="PENDING") pending=candidate.CommandId;
            else LastFinished=result.Code;
            Feedback=result.Code;
            if(result.Code=="STALE_REVISION" && aim.HasValue) Preview(aim.Value,true);
            return result;
        }

        public void Cancel(bool clearFeedback=true)
        {
            if(IsWorking) return;
            candidate=null; aim=null; operation=null;
            assetId=null;placementId=null;terrain=null; turns=0; PreviewCode=null;
            view.ClearPreview();
            if(clearFeedback) Feedback="";
        }
    }
}
