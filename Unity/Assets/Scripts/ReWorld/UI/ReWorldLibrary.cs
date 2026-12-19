using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using Newtonsoft.Json.Linq;
using ReWorld.Bridge;
using ReWorld.Contracts;
using ReWorld.Game;
using UnityEngine;
using UnityEngine.UI;

namespace ReWorld.UI
{
    public sealed partial class ReWorldShell
    {
        private bool winterShelf;
        private JArray journalRows;
        private string journalCursor,journalNext;
        private bool journalDirty=true;
        private readonly List<Texture2D> journalPhotos=new();
        private Coroutine photoLoad;
        private RectTransform confirmation;
        private Texture2D photoPreview;
        private Text diagnostics;
        private float nextDiagnostics,smoothedFps;
        private bool monitor;
        private string journalError;

        private void BuildBlueprints()
        {
            var title=UiKit.Stack(body,"Blueprint collection",6);
            UiKit.Label(title,"Blueprints",32,UiKit.Ink,true);
            UiKit.Label(title,"Unlock plans and pin what you want to build next.",14,UiKit.Muted);
            var tabs=UiKit.Row(body,"Collection");
            UiKit.Button(tabs,"Base",()=>{winterShelf=false;BuildPage();},!winterShelf);
            UiKit.Button(tabs,"Winter",()=>{winterShelf=true;BuildPage();},winterShelf);
            if(!Ready||art==null)return;
            foreach(var entry in art.assets)
            {
                var hint=Game.DescribeBlueprint(entry.assetId);
                if(hint?["asset"] is not JObject asset || (asset.Value<string>("collection")=="WINTER")!=winterShelf)continue;
                var row=UiKit.Row(body,entry.assetId,10,12,UiKit.Card);
                UiKit.Sprite(row,entry.thumbnail,86,86);
                var copy=UiKit.Stack(row,"Blueprint information",5);
                UiKit.Element(copy,-1,-1,-1,1);
                UiKit.Label(copy,asset.Value<string>("name"),17,UiKit.Ink,true);
                string status=hint.Value<string>("status");
                UiKit.Label(copy,Title(asset.Value<string>("rarity"))+" · "+Title(status),13,
                    status=="BUILDABLE"?UiKit.Green:UiKit.Muted,true);
                UiKit.Label(copy,CostText(asset["cost"]),12,UiKit.Muted);
                var choices=hint["missingRequirements"] as JArray;
                var missing=hint["missingResources"] as JArray;
                if(choices?.Count>0)
                    UiKit.Label(copy,string.Join("\n",choices.OfType<JObject>().Select(Requirement)),12,UiKit.Muted);
                else if(missing?.Count>0)
                    UiKit.Label(copy,"Need "+string.Join(", ",missing.OfType<JObject>().Select(x=>
                        $"{x.Value<long>("required")-x.Value<long>("have")} {Title(x.Value<string>("key"))}")),12,UiKit.Muted);
                string id=asset.Value<string>("blueprintId");
                bool pinned=hint.Value<bool>("pinned");
                UiKit.Button(copy,pinned?"Remove pinned goal":"Pin goal",()=>GameCommand(pinned?"UNPIN":"PIN",
                    new JObject{["blueprintId"]=id}),false,35);
            }
        }

        private static string Requirement(JObject item)
        {
            string type=item.Value<string>("type"),key=item.Value<string>("key");
            long need=item.Value<long?>("required")??0, have=item.Value<long?>("have")??0;
            return type switch
            {
                "WINDOW"=>key=="winter"?"Winter: December–February":"Christmas: December 15–31",
                "DISCOVERY"=>$"{Title(key)} discoveries {have}/{need}",
                "ANY_DISCOVERY"=>string.Join(" or ",item["choices"].OfType<JObject>().Select(choice=>
                    $"{Title(choice.Value<string>("key"))} {choice.Value<int>("have")}/{choice.Value<int>("required")}")),
                "CONTEXT_DISCOVERY"=>$"{Title(key?.Replace(':',' '))} {have}/{need}",
                "BLUEPRINT"=>"Unlock "+Title(key),
                "HABITAT"=>"Activate "+Title(key),
                _=>$"{Title(type)} {have}/{need}"
            };
        }

        private static string CostText(JToken cost)
        {
            if(cost==null)return "";
            var items=new List<string>();
            if(cost.Value<int?>("vitality")>0)items.Add(cost.Value<int>("vitality")+" Vitality");
            if(cost.Value<int?>("land")>0)items.Add(cost.Value<int>("land")+" Land");
            if(cost["essence"] is JObject essence)
                items.AddRange(essence.Properties().Select(item=>item.Value+" "+Title(item.Name)));
            return string.Join(" · ",items);
        }

        private void GameCommand(string kind,JObject payload)
        {
            if(Game==null)return;
            var commandId=Guid.NewGuid().ToString("D");
            var result=Game.Submit(new GameCommand(commandId,kind,Game.Revision,payload));
            Say(Friendly(result.Code));
            if(result.Code=="PENDING")pendingGameCommand=commandId;
            nextPoll=0;
        }

        private void PollJournal()
        {
            if(!journalDirty || waiting)return;
            var args=new JObject {["limit"]=8};
            if(journalCursor!=null)args["cursor"]=journalCursor;
            var reply=Provider.Request("getDiscoveryRecords",args);
            if(reply.Code=="BUSY")return;
            journalDirty=false;
            if(reply.IsSuccess)
            {
                journalRows=reply.Data?["records"] as JArray;
                journalNext=reply.Data?.Value<string>("nextCursor");
                journalError=null;
            }
            else journalError=reply.Message??Friendly(reply.Code);
            if(CurrentPage==Page.Journal)RefreshScrollingPage();
        }

        private void BuildJournal()
        {
            UnloadPhotos();
            UiKit.Label(body,"Field journal",32,UiKit.Ink,true);
            if(debug!=null){UiKit.Label(Section("DEBUG journal"),"Simulations update the game save. Field photos stay in NORMAL.",14,UiKit.Muted);return;}
            if(journalRows==null || journalRows.Count==0)
            {
                var card=Section(journalDirty?"Loading discoveries":"No discoveries yet");
                if(journalError!=null)
                {
                    UiKit.Label(card,journalError,14,UiKit.Warning);
                    UiKit.Button(card,"Refresh journal",()=>{journalDirty=true;nextPoll=0;});
                }
                else if(!journalDirty)
                {
                    UiKit.Label(card,"Your discoveries will appear here after you save them on a walk.",14,UiKit.Muted);
                    UiKit.Button(card,"Go to Explore",()=>Navigate(Page.Explore),true);
                }
                return;
            }
            var jobs=new List<(RawImage image,string id,string photoRef)>();
            foreach(var record in journalRows.OfType<JObject>())
            {
                string id=record.Value<string>("captureId"),photo=record.Value<string>("photoRef");
                var row=UiKit.Row(body,"Journal entry",10,12,UiKit.Card);
                if(!string.IsNullOrEmpty(photo))
                {
                    var imageRect=UiKit.Rect(row,"Photo thumbnail");
                    UiKit.Element(imageRect,66,66);
                    var image=imageRect.gameObject.AddComponent<RawImage>();image.color=UiKit.Soft;image.raycastTarget=false;
                    jobs.Add((image,id,photo));
                }
                var copy=UiKit.Stack(row,"Journal information",4);
                UiKit.Element(copy,-1,-1,-1,1);
                UiKit.Label(copy,Title(record.Value<string>("primaryEssence")),17,UiKit.Ink,true);
                UiKit.Label(copy,(record.Value<string>("gameDate")??"")+
                    " · "+Title(record.Value<string>("duplicateStatus")),13,UiKit.Muted);
                UiKit.Label(copy,CaptureReward(record),13,UiKit.Green,true);
                var tags=record["contextTags"]?.Values<string>().Select(Title).ToArray();
                if(tags?.Length>0)UiKit.Label(copy,string.Join(", ",tags),12,UiKit.Muted);
                if(!string.IsNullOrEmpty(photo))
                {
                    var photoActions=UiKit.Row(copy,"Photo actions",5);
                    UiKit.Button(photoActions,"View",()=>ViewPhoto(id,photo),false,35);
                    UiKit.Button(photoActions,"Delete",()=>Confirm("Delete this photo?",
                        "The discovery record and any earned rewards will stay in your journal.",
                        ()=>BeginNative("deleteDiscoveryMedia",new JObject{["captureId"]=id},reply=>
                        {
                            ShowReply(reply);
                            if(reply.IsSuccess){journalDirty=true;nextPoll=0;}
                        })),false,35);
                }
            }
            var navRow=UiKit.Row(body,"Journal pages");
            UiKit.Button(navRow,"Newest",()=>{journalCursor=null;journalDirty=true;nextPoll=0;});
            if(journalNext!=null)UiKit.Button(navRow,"Older",()=>{journalCursor=journalNext;journalDirty=true;nextPoll=0;},true);
            if(Application.isPlaying && jobs.Count>0) photoLoad=StartCoroutine(LoadPhotos(jobs));
        }

        private IEnumerator LoadPhotos(List<(RawImage image,string id,string photoRef)> jobs)
        {
            foreach(var job in jobs)
            {
                yield return null;
                if(job.image==null || CurrentPage!=Page.Journal)continue;
                byte[] jpeg=LoadThumbnail(job.id,job.photoRef);
                if(jpeg==null || jpeg.Length==0)continue;
                var texture=new Texture2D(2,2,TextureFormat.RGB24,false);
                if(texture.LoadImage(jpeg,true))
                {
                    journalPhotos.Add(texture);job.image.texture=texture;job.image.color=UiKit.White;
                }
                else Destroy(texture);
            }
        }

        // Decode a sampled copy from the same private file used by the journal thumbnail.
        private void ViewPhoto(string id,string photoRef)
        {
            byte[] bytes=LoadThumbnail(id,photoRef,4);
            if(bytes==null || bytes.Length==0){Say("This photo is unavailable.");return;}
            var reader=new Texture2D(2,2,TextureFormat.RGB24,false);
            if(!reader.LoadImage(bytes,true)){Destroy(reader);Say("This photo could not be opened.");return;}
            var card=OpenSheet("Photo preview");
            photoPreview=reader;
            UiKit.Label(card,"Discovery photo",21,UiKit.Ink,true);
            var slot=UiKit.Rect(card,"Photo slot");
            UiKit.Element(slot,225);
            var imageRect=UiKit.Rect(slot,"Photo");
            UiKit.Fill(imageRect);
            var image=imageRect.gameObject.AddComponent<RawImage>();
            image.texture=reader;image.raycastTarget=false;
            var aspect=imageRect.gameObject.AddComponent<AspectRatioFitter>();
            aspect.aspectMode=AspectRatioFitter.AspectMode.FitInParent;
            aspect.aspectRatio=(float)reader.width/reader.height;
            UiKit.Button(card,"Close",CloseConfirmation,true);
        }

        private static byte[] LoadThumbnail(string id,string photoRef,int sample=8)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if(!Guid.TryParseExact(id,"D",out _) || photoRef!="private/discoveries/"+id+".jpg")return null;
            try
            {
                using var player=new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using var activity=player.GetStatic<AndroidJavaObject>("currentActivity");
                using var files=activity.Call<AndroidJavaObject>("getFilesDir");
                string path=Path.Combine(files.Call<string>("getAbsolutePath"),"discoveries",id+".jpg");
                if(!File.Exists(path))return null;
                using var factory=new AndroidJavaClass("android.graphics.BitmapFactory");
                using var options=new AndroidJavaObject("android.graphics.BitmapFactory$Options");
                options.Set("inSampleSize",sample);
                using var bitmap=factory.CallStatic<AndroidJavaObject>("decodeFile",path,options);
                if(bitmap==null)return null;
                using var stream=new AndroidJavaObject("java.io.ByteArrayOutputStream");
                using var formats=new AndroidJavaClass("android.graphics.Bitmap$CompressFormat");
                using var format=formats.GetStatic<AndroidJavaObject>("JPEG");
                if(!bitmap.Call<bool>("compress",format,75,stream))return null;
                bitmap.Call("recycle");
                var bytes=stream.Call<sbyte[]>("toByteArray");
                return bytes?.Select(value=>unchecked((byte)value)).ToArray();
            }
            catch(AndroidJavaException){return null;}
#endif
            return null;
        }

        private void UnloadPhotos()
        {
            if(photoLoad!=null)StopCoroutine(photoLoad);
            photoLoad=null;
            foreach(var photo in journalPhotos)Destroy(photo);
            journalPhotos.Clear();
        }

        private RectTransform OpenSheet(string name)
        {
            CloseConfirmation();
            confirmation=UiKit.Rect(safe,name);
            UiKit.Fill(confirmation);UiKit.Surface(confirmation,new Color(.05f,.12f,.09f,.45f));
            var card=UiKit.Stack(confirmation,"Dialog card",12,19,UiKit.Card);
            UiKit.Anchor(card,new Vector2(.07f,.5f),new Vector2(.93f,.5f),Vector2.zero,Vector2.zero);
            card.gameObject.AddComponent<ContentSizeFitter>().verticalFit=ContentSizeFitter.FitMode.PreferredSize;
            dialogWait=Time.unscaledTime+.18f;
            return card;
        }

        private void Confirm(string title,string description,Action action)
        {
            var card=OpenSheet("Confirmation");
            UiKit.Label(card,title,21,UiKit.Ink,true);
            UiKit.Label(card,description,14,UiKit.Muted);
            var row=UiKit.Row(card,"Consent");
            UiKit.Button(row,"Cancel",CloseConfirmation);
            UiKit.Button(row,"Confirm",()=>{CloseConfirmation();action();},true);
        }

        private void CloseConfirmation()
        {
            if(confirmation!=null)Release(confirmation.gameObject);
            confirmation=null;
            if(photoPreview!=null)Destroy(photoPreview);
            photoPreview=null;
        }

        private void BuildSettings()
        {
            UiKit.Label(body,"Settings",32,UiKit.Ink,true);
            var privacy=Section("Privacy & permissions");
            UiKit.Label(privacy,"Camera and precise location are used during exploration. Photos stay in this app’s journal.",14,UiKit.Muted);
            UiKit.Button(privacy,"Android app settings",OpenAndroidSettings);
            UiKit.Button(privacy,"Manage journal photos",()=>Navigate(Page.Journal));
            // Android clears both the native and Unity stores together through its storage controls.
            UiKit.Button(privacy,"Reset local app data",()=>Confirm("Reset local app data?",
                "This removes photos, explored regions and all progress. In Android app settings, open Storage and choose Clear data.",
                OpenAndroidSettings));
            var system=Section("System monitor");
            UiKit.Button(system,monitor?"Hide diagnostics":"Show diagnostics",()=>{monitor=!monitor;BuildPage();});
            diagnostics=monitor?UiKit.Label(system,"Waiting for device diagnostics…",13,UiKit.Muted):null;
            nextDiagnostics=0;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            BuildDeveloperSettings(Section("Developer mode"));
#endif
        }

        private void PollDiagnostics()
        {
            if(!monitor || diagnostics==null || Time.unscaledTime<nextDiagnostics)return;
            nextDiagnostics=Time.unscaledTime+1.5f;
            // Native diagnostics are read-only in either mode. The displayed save is the selected store.
            var reply=bootstrap?.Provider?.Request("getDiagnostics");
            var data=reply?.Data?["snapshot"] as JObject;
            var workers=data?["workers"] as JArray;
            string lines=workers==null?"Native worker data unavailable":string.Join("\n",
                workers.OfType<JObject>().Select(w=>$"{w.Value<string>("name")} · thread {w["threadId"]}\n{w["state"]} · queue {w["queueDepth"]}/{w["queueCapacity"]} · {w.Value<long>("taskCount")} tasks" +
                    (w.Value<long?>("lastDurationMs") is long ms ? $" · {ms} ms" : "")+
                    (w.Value<long?>("errorCount") is long total ? $" · {total} errors" : " · error count unavailable")+
                    (w.Value<string>("lastError") is string error ? $"\nLast task error: {error}" : "")));
            string measured=smoothedFps>0?$"{smoothedFps:F0} FPS":"FPS unavailable";
            Set(diagnostics,lines+$"\n{Game.Mode} save revision {Game.Revision} · {Friendly(Game.SaveStatus)}\n{measured}"+
                (analysisMs>0?$"\nLast analysis {analysisMs:F0} ms":""));
        }

        private void OpenAndroidSettings()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using var player=new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using var activity=player.GetStatic<AndroidJavaObject>("currentActivity");
                using var uriType=new AndroidJavaClass("android.net.Uri");
                using var uri=uriType.CallStatic<AndroidJavaObject>("parse","package:"+Application.identifier);
                using var intent=new AndroidJavaObject("android.content.Intent","android.settings.APPLICATION_DETAILS_SETTINGS",uri);
                activity.Call("startActivity",intent);
            }
            catch(AndroidJavaException e){Say(e.Message);}
#else
            Say("Open Android Settings on a phone.");
#endif
        }

        private bool debugSavePending;

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        public bool ToggleDebug()
        {
            if(world?.Controller==null || bootstrap?.Game==null || world.Controller.IsWorking ||
                Game?.SaveStatus=="PENDING" || waiting)
            {
                Say("Wait for the current save to finish.");
                return false;
            }
            if(debug!=null)
            {
                if(!world.BindEngine(bootstrap.Game))return false;
                debug.Dispose();debug=null;bootstrap.PollNative=true;
            }
            else
            {
                var live = bootstrap.Provider?.Request("getSessionSnapshot");
                if(live?.IsSuccess != true)
                {
                    Say("Wait for the outdoor session status, then retry.");
                    return false;
                }
                string state = live.Data?["snapshot"]?.Value<string>("state");
                if(state is "ACTIVE" or "PAUSED" or "VERIFYING" or "ENDING")
                {
                    Say("Finish your outdoor session first.");
                    return false;
                }
                try
                {
                    var opened=GameEngine.OpenDebug(world.Catalog,Path.Combine(Application.persistentDataPath,"GameSaves-v1"));
                    if(!world.BindEngine(opened)){opened.Dispose();return false;}
                    debug=opened;bootstrap.PollNative=false;
                }
                catch(Exception error){Say(error.Message);return false;}
            }
            revision=-1;saveState="";snapshot=null;capture=null;captureId=null;grant=null;session=null;mapPage=null;
            waiting=false;mapPending=false;debugSavePending=false;journalRows=null;journalCursor=null;journalDirty=true;
            Say("");Navigate(Page.Settings);
            return true;
        }

        private void DebugResult(CommandResult result)
        {
            // Developer edits use save status directly because they have no command ID.
            if(result.Code=="PENDING")debugSavePending=true;
            Say(result.Message??Friendly(result.Code));nextPoll=0;
        }

#endif
    }
}
