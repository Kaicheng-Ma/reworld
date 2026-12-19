using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using ReWorld.Bridge;
using UnityEngine;
using UnityEngine.UI;

namespace ReWorld.UI
{
    public sealed partial class ReWorldShell
    {
        private JObject session,capture,mapPage,mapQuery;
        private string captureId,grant;
        private ExploreMapView map;
        private RectTransform exploreControls;
        private Text exploreMetrics,mapCount,exploreTimer,exploreState,exploreGps,mapEmpty;
        private string exploreSignature;
        private bool mapPending;
        private string op;
        private JObject arguments;
        private Action<BridgeReply> completed;
        private float expiry,nextMap;
        private float analysisMs;
        private bool photoVerification, awaitingLocationPermission;

        private void PollNative()
        {
            if(!Ready)return;
            if(Provider==null)
            {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                if(debug!=null && CurrentPage==Page.Explore)RefreshDebugWalkData();
#endif
                if(CurrentPage==Page.Settings)PollDiagnostics();
                return;
            }
            if(op!=null)
            {
                var pending=Provider.Request(op,arguments);
                if(pending.Code!="BUSY" || Time.unscaledTime>=expiry)
                {
                    var done=completed;
                    op=null;completed=null;waiting=false;
                    if(pending.Code=="BUSY") Say("Still waiting on the device. Try again.");
                    else done?.Invoke(pending);
                }
            }
            if(CurrentPage==Page.Explore || CurrentPage==Page.Home || captureId!=null)
            {
                var reply=Provider.Request("getSessionSnapshot");
                if(reply.IsSuccess)session=reply.Data?["snapshot"] as JObject;
            }
            if(captureId!=null)
            {
                var reply=Provider.Request("getCaptureStatus",new JObject {["captureId"]=captureId});
                if(reply.IsSuccess && reply.Data!=null)
                {
                    string previous=capture?.Value<string>("state");
                    capture=reply.Data;
                    analysisMs=capture.Value<float?>("elapsedMs")??analysisMs;
                    if(CaptureState=="VERIFIED")grant=capture["result"]?.Value<string>("verificationId");
                    if(CaptureState=="CONFIRMED" && previous!="CONFIRMED")
                    {
                        journalDirty=true;
                        Debug.Log("REWORLD WP08 CAPTURE confirmed");
                    }
                }
            }
            if(CurrentPage==Page.Explore && map!=null && Time.unscaledTime>=nextMap)
            {
                if(!mapPending) mapQuery=map.Window();
                var args=new JObject();
                if(mapQuery!=null)args["bounds"]=mapQuery.DeepClone();
                var grid=Provider.Request("getVisitedRegions",args);
                mapPending=grid.Code=="BUSY";
                if(grid.IsSuccess && grid.Data?["snapshot"] is JObject region)
                {
                    mapPage=region;map.Display(region,SessionState=="ACTIVE" && session?.Value<string>("locationQuality")=="GOOD");
                }
                nextMap=Time.unscaledTime+(mapPending ? .5f : 1.1f);
            }
            if(CurrentPage==Page.Journal) PollJournal();
            if(CurrentPage==Page.Settings) PollDiagnostics();
        }

        private void BeginNative(string operation,JObject payload,Action<BridgeReply> onComplete)
        {
            if(Provider==null || !Ready){Say("This action needs the Android game in NORMAL mode.");return;}
            if(waiting){Say("Finishing the previous action…");return;}
            var reply=Provider.Request(operation,payload);
            if(reply.Code=="BUSY")
            {
                op=operation;arguments=payload;completed=onComplete;expiry=Time.unscaledTime+12f;waiting=true;
                Say("Waiting for the device…");
            }
            else onComplete(reply);
            nextPoll=0;
        }

        private void AllowLocation()
        {
            var reply=Provider?.Request("requestPermissions",new JObject {["permissions"]=new JArray("LOCATION")});
            if(reply==null) Say("Location is available in the Android game.");
            else if(reply.Data?.Value<bool?>("preciseLocationGranted")==true) Say("Precise location is allowed.");
            else if(reply.Code=="BUSY")
            {
                awaitingLocationPermission=true;
                Say("Choose precise location in the Android permission prompt.");
            }
            else ShowReply(reply);
        }

        private void ReadLocationPermissionOnReturn()
        {
            if(!awaitingLocationPermission)return;
            awaitingLocationPermission=false;
#if UNITY_ANDROID && !UNITY_EDITOR
            // Read the system result without invoking the native permission request again.
            bool granted=UnityEngine.Android.Permission.HasUserAuthorizedPermission(UnityEngine.Android.Permission.FineLocation);
            Say(granted?"Precise location is allowed.":"Precise location is required to start a walk.");
#endif
        }

        private string SessionState=>session?.Value<string>("state")??"IDLE";
        private string CaptureState=>capture?.Value<string>("state")??"";
        private string SessionId=>session?.Value<string>("sessionId");

        private void Camera(bool verify)
        {
            if(Provider==null || !Ready){Say("Camera is available in the Android game in NORMAL mode.");return;}
            if(waiting){Say("Finishing the previous action…");return;}
            var reply=Provider.Request(verify?"beginVerificationCapture":"captureDiscovery");
            if(!reply.IsSuccess){ShowReply(reply);return;}
            photoVerification=verify;captureId=reply.Data?.Value<string>("captureId");
            // Capture status owns progress and error messages after Android accepts the launch.
            capture=new JObject {["state"]="OPENING"};grant=null;Say("");
            exploreSignature=null;
            Debug.Log("REWORLD WP08 CAMERA "+(verify?"outdoor":"discovery")+" opened");
        }

        private void SessionAction(string operation)
        {
            var payload=operation=="startSession" ? new JObject{["verificationId"]=grant} : new JObject{["sessionId"]=SessionId};
            BeginNative(operation,payload,result=>
            {
                if(result.IsSuccess)
                {
                    if(operation=="startSession") {grant=null;captureId=null;capture=null;}
                    Say("");
                    nextPoll=0;
                }
                else
                {
                    if(operation=="startSession" && result.Code=="INVALID_STATE") {grant=null;captureId=null;capture=null;}
                    ShowReply(result);
                }
                exploreSignature=null;
            });
        }

        private static string Friendly(string code) => code switch
        {
            "BUSY"=>"The device is busy. Try again.",
            "PERMISSION_DENIED"=>"Permission is needed. Check Android app permissions.",
            "INSUFFICIENT_RESOURCES"=>"You need more resources for that.",
            "WORLD_UNAVAILABLE"=>"The island is still loading.",
            "NO_ADJACENT_LAND"=>"Choose a tile next to your island.",
            "OUT_OF_BOUNDS"=>"This is outside the island.",
            "OCCUPIED"=>"This space is occupied.",
            "LAND_LOCKED"=>"Expand here first.",
            "INCOMPATIBLE_TERRAIN"=>"This item needs a different surface.",
            "PIN_LIMIT"=>"You can pin up to three blueprints.",
            "SAVED"=>"Saved",
            "RECOVERY_REQUIRED"=>"Save recovery is needed.",
            "UNKNOWN_OPERATION"=>"The current provider does not support this action.",
            _=>Title(code)
        };

        private void ShowReply(BridgeReply reply)
        {
            if(reply==null){Say("The device did not respond.");return;}
            Say(reply.IsSuccess?"":string.IsNullOrWhiteSpace(reply.Message)?Friendly(reply.Code):reply.Message);
        }

        private void BuildExplore()
        {
            UiKit.Label(body,"Explore",32,UiKit.Ink,true);
            var card=Section("Outdoor session");
            var overview=UiKit.Row(card,"Walk status",12,12,UiKit.Soft);
            exploreTimer=UiKit.Label(overview,"0:00",32,UiKit.Ink,true);
            UiKit.Element(exploreTimer.rectTransform,-1,92,0,0);
            var details=UiKit.Stack(overview,"Session status and GPS",2);
            UiKit.Element(details,-1,-1,-1,1);
            exploreState=UiKit.Label(details,"Getting ready",15,UiKit.Ink,true);
            exploreGps=UiKit.Label(details,"",12,UiKit.Muted);
            exploreMetrics=UiKit.Label(card,"",13,UiKit.Muted);
            exploreControls=UiKit.Stack(card,"Session actions",7);
            var mapCard=Section("Exploration map");
            var surface=UiKit.Rect(mapCard,"Visited cells");
            UiKit.Element(surface,230);
            map=surface.gameObject.AddComponent<ExploreMapView>();map.raycastTarget=true;
            var mapStatus=debug==null?UiKit.Label(mapCard,"",11,UiKit.Muted):null;
            Button networkSettings=null;
            if (mapStatus!=null)
            {
                networkSettings=UiKit.Button(mapCard,"Network settings",AmapReveal.OpenNetworkSettings,false,36);
                networkSettings.gameObject.SetActive(false);
            }
            map.Configure(mapStatus,networkSettings);
            if(mapPage!=null)map.Display(mapPage,false);
            mapEmpty=UiKit.Label(surface,"",14,UiKit.Muted,true,TextAnchor.MiddleCenter);
            UiKit.Anchor(mapEmpty.rectTransform,Vector2.zero,Vector2.one,new Vector2(20,0),new Vector2(-20,0));
            var tools=UiKit.Row(mapCard,"Map controls");
            mapCount=UiKit.Label(tools,"",13,UiKit.Muted);
            UiKit.Element(mapCount.rectTransform,-1,-1,-1,2);
            UiKit.Button(tools,"Recenter",()=>map.Recenter(),false,36,90);
            var legend=UiKit.Row(mapCard,"Map legend",7);
            Legend(legend,"Explored",UiKit.MapExplored);
            Legend(legend,"Fog",UiKit.MapFog);
            Legend(legend,"Current cell",UiKit.MapCurrent);
            RefreshExplore();
        }

        private static void Legend(Transform parent,string name,Color color)
        {
            var key=UiKit.Row(parent,name+" legend",5);
            UiKit.Element(key,-1,-1,-1,1);
            var swatch=UiKit.Rect(key,"Swatch");
            UiKit.Element(swatch,10,10);
            UiKit.Surface(swatch,color,false);
            UiKit.Label(key,name,11,UiKit.Muted);
        }

        // Android requests fixes only during an active walk. Keep that separate from reception quality.
        private static string GpsStatus(string state, bool serviceReady, string quality)
        {
            if(state!="ACTIVE")return "";
            if(!serviceReady)return "Starting GPS";
            return quality switch
            {
                "GOOD"=>"GPS Good",
                "WEAK"=>"GPS signal weak",
                _=>"Waiting for GPS fix"
            };
        }

        private void RefreshExplore()
        {
            if(exploreControls==null)return;
            string state=SessionState;
            long seconds=session?.Value<long?>("activeSeconds")??0;
            string gps=session?.Value<string>("locationQuality")??"UNAVAILABLE";
            int newCells=session?.Value<int?>("newRegionsThisSession")??0;
            Set(exploreTimer,$"{seconds/60}:{seconds%60:00}");
            Set(exploreState,debug!=null?$"DEBUG · {Title(state)}":state=="IDLE"?"Ready to explore":Title(state));
            bool serviceReady=session?.Value<bool>("serviceReady")==true;
            string cells=$"{newCells} new {(debug!=null?"test cells":"cells")}";
            string gpsStatus=debug==null ? GpsStatus(state,serviceReady,gps) : "";
            Set(exploreGps,string.IsNullOrEmpty(gpsStatus)?cells:$"{gpsStatus} \u00b7 {cells}");
            string reason=session?.Value<string>("reason");
            string hint=debug!=null?"Simulated walk with manually advanced time.":session==null?"Waiting for the location service…":
                !string.IsNullOrEmpty(reason)?Title(reason):state=="IDLE"?"Take a wide outdoor photo to start a walk.":"";
            Set(exploreMetrics,hint);
            exploreMetrics.gameObject.SetActive(hint.Length>0);
            long? total=mapPage?.Value<long?>("totalVisited");
            Set(mapCount,total.HasValue?$"{total.Value} {(debug!=null?"test cells":"explored cells")}":"Map awaiting location data");
            Set(mapEmpty,map.HasViewport?"":debug!=null?"Add a test cell to reveal the map.":total==0?"Explore a cell to reveal the map.":"Waiting for explored cells");
            string reward=CaptureReward(capture?["result"] as JObject);
            // The service can become ready before the GPS quality changes.
            string signature=$"{state}|{gps}|{serviceReady}|{CaptureState}|{grant}|{newCells}|{reward}|{debug!=null}|{Ready}|{waiting}|"+
                (state=="ENDED" || debug!=null ? revision : 0);
            if(signature==exploreSignature)return;
            exploreSignature=signature;
            Empty(exploreControls);
            if(!Ready)return;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if(debug!=null)
            {
                BuildDebugWalkActions(exploreControls,state);
                if(state=="ENDED")BuildWalkSummary(seconds,newCells);
                return;
            }
#endif
            if(state=="ACTIVE")
            {
                if(serviceReady)
                    UiKit.Button(exploreControls,"Capture a discovery",()=>Camera(false),true);
                else UiKit.Label(exploreControls,"Starting the location service…",14,UiKit.Muted);
                var row=UiKit.Row(exploreControls,"Active session");
                UiKit.Button(row,"Pause",()=>SessionAction("pauseSession"));
                UiKit.Button(row,"End walk",()=>SessionAction("endSession"));
            }
            else if(state=="PAUSED")
            {
                var row=UiKit.Row(exploreControls,"Paused session");
                UiKit.Button(row,"Resume",()=>SessionAction("resumeSession"),true);
                UiKit.Button(row,"End walk",()=>SessionAction("endSession"));
                UiKit.Button(exploreControls,"Allow precise location",AllowLocation);
            }
            else if(state!="ENDING")
            {
                if(!string.IsNullOrWhiteSpace(grant))
                    UiKit.Button(exploreControls,"Begin verified walk",()=>SessionAction("startSession"),true);
                else
                    UiKit.Button(exploreControls,"Verify outdoors",()=>Camera(true),true);
                UiKit.Button(exploreControls,"Allow precise location",AllowLocation);
            }
            if(captureId!=null && !string.IsNullOrEmpty(CaptureState))
            {
                UiKit.Label(exploreControls,CaptureText(reward),14,UiKit.Muted);
                if(!photoVerification && (CaptureState=="MATCH" || CaptureState=="PENDING_CONFIRMATION" || CaptureState=="STORAGE_ERROR") &&
                    capture["candidates"] is JArray eligible)
                    foreach(var option in eligible.OfType<JObject>())
                    {
                        string value=option.Value<string>("essence");
                        UiKit.Button(exploreControls,"Save "+Title(value),()=>BeginNative("confirmCandidate",
                            new JObject{["captureId"]=captureId,["essence"]=value},ShowReply));
                    }
                if(CaptureState=="OUTDOOR_CONFIRMATION")
                    UiKit.Button(exploreControls,"I am outdoors",()=>BeginNative("confirmOutdoor",
                        new JObject{["captureId"]=captureId},ShowReply));
            }
            if(state=="ENDED")BuildWalkSummary(seconds,newCells);
        }

        private void BuildWalkSummary(long seconds,int newCells)
        {
            var summary=UiKit.Stack(exploreControls,"Walk summary",5,10,UiKit.Soft);
            UiKit.Label(summary,debug!=null?"DEBUG walk summary":"Walk summary",17,UiKit.Ink,true);
            var rewards=SessionId==null?null:snapshot?["sessionRewards"]?[SessionId] as JObject;
            var final=session?["summary"] as JObject;
            long time=final?.Value<long>("activeSeconds")??seconds;
            UiKit.Label(summary,$"{time/60} min {time%60:00} s · {final?.Value<int>("newRegions")??newCells} new cells",14,UiKit.Muted);
            if(rewards!=null)
            {
                string materials=string.Join(" · ",((JObject)rewards["essence"]).Properties().Where(p=>p.Value.Value<long>()>0)
                    .Select(p=>"+"+p.Value+" "+Title(p.Name)));
                UiKit.Label(summary,$"{rewards.Value<int>("discoveries")} discoveries · +{rewards.Value<long>("vitality")} Vitality · +{rewards.Value<long>("land")} Land"+
                    (materials.Length>0?"\n"+materials:""),14,UiKit.Muted);
                var unlocked=rewards["blueprints"].Values<string>().Select(DisplayAsset).ToArray();
                if(unlocked.Length>0)UiKit.Label(summary,"Unlocked "+string.Join(", ",unlocked),13,UiKit.Green,true);
            }
        }

        private string CaptureText(string reward) => CaptureState switch
        {
            "OPENING"=>"Opening the camera…",
            "CANCELED"=>"Camera canceled.",
            "CAMERA_DISABLED"=>"Android blocked camera access. Check camera permission in Settings.",
            "CAMERA_TIMEOUT"=>"The camera preview did not start. Try again.",
            "CAMERA_ERROR"=>"The camera could not open. Try again.",
            "CAPTURING" or "ANALYZING"=>"Analyzing on this device…",
            "VERIFIED"=>"Outdoor photo accepted.",
            "REJECTED"=>"Strong indoor evidence. Try a wider outdoor view.",
            "RETAKE_REQUIRED"=>"Try another photo with a wider view.",
            "OUTDOOR_CONFIRMATION"=>"Evidence is still unclear. Confirm if you are outdoors.",
            "PENDING_CONFIRMATION" or "MATCH"=>"Choose the main element.",
            "SAVING"=>"Saving the discovery…",
            "CONFIRMED"=>Title(capture?["result"]?.Value<string>("primaryEssence"))+" · "+reward,
            _=>Friendly(CaptureState)
        };

        private string CaptureReward(JObject record)
        {
            if(record==null)return "";
            if(record.Value<string>("duplicateStatus")=="EXACT")return "Exact duplicate · no reward";
            string id=record.Value<string>("captureId");
            if(id==null)return "";
            var reward=snapshot?["captureRewards"]?[id] as JObject;
            if(reward!=null)
            {
                int amount=reward.Value<int>("amount"),land=reward.Value<int>("land");
                return amount==0 && land==0?"Daily reward limit reached":$"+{amount} {Title(reward.Value<string>("essence"))} · +{land} Land";
            }
            // An older save knows the capture ID even when the native event has a separate ID.
            if(snapshot?["captureIds"]?.Values<string>().Contains(id)==true)return "Historical reward details unavailable";
            return "Waiting for game save";
        }
    }
}
