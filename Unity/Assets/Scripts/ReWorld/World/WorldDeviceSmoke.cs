#if DEVELOPMENT_BUILD && UNITY_ANDROID && !UNITY_EDITOR
using System;
using System.Collections;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace ReWorld.World
{
    /// <summary>Runs real WP05 transactions and renderer updates in an isolated device DEBUG save.</summary>
    internal static class WorldDeviceSmoke
    {
        internal static IEnumerator Run(WorldRuntime world)
        {
            var check=Verify(world);
            while(true)
            {
                object wait;
                try {if(!check.MoveNext()) break;wait=check.Current;}
                catch(Exception error){Debug.LogError("REWORLD WP07 DEVICE FAIL "+error.Message);break;}
                yield return wait;
            }
        }

        private static IEnumerator Verify(WorldRuntime world)
        {
            var edit=world.Controller;
            long initialV=world.Game.Snapshot()["balance"].Value<long>("vitality");
            long initialF=world.Game.Snapshot()["balance"]["essence"].Value<long>("FLORA");
            yield return Build("broadleaf_tree",0,0);
            Check(world.Game.Snapshot()["balance"].Value<long>("vitality")==initialV-8,"tree vitality charge");
            Check(world.Game.Snapshot()["balance"]["essence"].Value<long>("FLORA")==initialF-2,"tree essence charge");
            long after=world.Game.Revision;
            edit.SelectAsset("flower_bed");edit.SelectTile(new Vector2Int(0,0));
            Check(edit.PreviewCode=="OCCUPIED" && edit.Confirm()==null,"overlap preview");edit.Cancel();
            Check(world.Game.Revision==after,"invalid preview and cancel did not write");
            yield return Build("flower_bed",1,0);
            yield return Build("flower_bed",0,1);
            Check(edit.Habitats.Any(region=>region.RuleId=="butterfly_habitat"),"butterfly area");
            Check(world.Game.Snapshot()["habitatAchievements"]["butterfly_habitat"]!=null,"atomic historical record");
            Debug.Log("REWORLD WP07 DEVICE BASE charged=8V+2FLORA habitat=butterfly_habitat");
            yield return new WaitForSecondsRealtime(6);
            string stored=edit.Layout.At(new Vector2Int(0,1),world.registry);
            edit.SelectRemove(stored);yield return Accept();
            Check(!edit.Habitats.Any(region=>region.RuleId=="butterfly_habitat") &&
                world.Game.Snapshot()["habitatAchievements"]["butterfly_habitat"]!=null,"store removes active effect, history persists");
            long vitality=world.Game.Snapshot()["balance"].Value<long>("vitality");
            edit.SelectAsset("flower_bed",true);edit.SelectTile(new Vector2Int(0,1));yield return Accept();
            Check(world.Game.Snapshot()["balance"].Value<long>("vitality")==vitality,"redeploy is free");
            edit.SelectExpand();edit.SelectTile(new Vector2Int(4,2));yield return Accept();
            edit.SelectTerrain("WATER");edit.SelectTile(new Vector2Int(4,2));yield return Accept();
            edit.SelectAsset("pine_tree");edit.SelectTile(new Vector2Int(4,2));
            Check(edit.PreviewCode=="INCOMPATIBLE_TERRAIN","water rules");edit.Cancel();
            yield return Build("snowpine",2,3);yield return Build("snowpine",3,3);yield return Build("snowpine",3,2);
            yield return Build("winter_lantern",2,2);
            Check(edit.Habitats.Any(region=>region.RuleId=="winter_habitat"),"winter area");
            Check(edit.Layout.Tiles.Count==17 && world.renderView.LiveEffects==2 && world.Game.SaveStatus=="SAVED","saved tiles and rendered local effects");
            Debug.Log("REWORLD WP07 DEVICE PASS winter+butterfly tiles=17 effects=2 save=SAVED");

            IEnumerator Build(string id,int x,int z)
            {
                edit.SelectAsset(id); edit.SelectTile(new Vector2Int(x,z));
                return Accept();
            }

            IEnumerator Accept()
            {
                var result=edit.Confirm();
                Check(result?.Code=="PENDING","expected pending: "+edit.Feedback);
                float until=Time.realtimeSinceStartup+5f;
                while(edit.IsWorking && Time.realtimeSinceStartup<until)yield return null;
                Check(!edit.IsWorking && edit.LastFinished=="OK","command save: "+edit.Feedback);
            }
        }

        private static void Check(bool ok,string message)
        {
            if(!ok)throw new InvalidOperationException(message);
        }
    }
}
#endif
