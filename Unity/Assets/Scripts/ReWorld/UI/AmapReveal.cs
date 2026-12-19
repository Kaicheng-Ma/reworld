using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UI;

namespace ReWorld.UI
{
    /// <summary>Fetches an official AMap static image and draws it only inside visited grid cells.</summary>
    [RequireComponent(typeof(CanvasRenderer))]
    public sealed class AmapReveal : MaskableGraphic
    {
        // Grid v1 uses 100 projected meters and coordinates representing the center of each cell.
        private const double EarthRadius = 6378137;
        private const double CellMeters = 100;
        private const int ImageWidth = 1024;
        private const int ImageHeight = 768;
        private const string KeyFile = "amap-web-key.txt";
        private const string Api = "https://restapi.amap.com/v3/";

        private ExploreMapView map;
        private Text status;
        private Button networkSettings;
        private bool? hasRoute;
        private float checkNetworkAfter;
        private string key;
        private Texture2D basemap;
        private Vector2Int requestedAnchor;
        private Rect coverage;
        private UnityWebRequest request;
        private Coroutine pending;
        private float readyAfter;
        private float retryAfter;
        public override Texture mainTexture => basemap != null ? basemap : Texture2D.whiteTexture;

        internal void Bind(ExploreMapView mapView, Text mapStatus, Button settingsButton)
        {
            map = mapView;
            status = mapStatus;
            networkSettings = settingsButton;
            raycastTarget = false;
            try
            {
                var path = Path.Combine(Application.persistentDataPath, KeyFile);
                if (File.Exists(path)) key = File.ReadAllText(path).Trim();
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            status.text = string.IsNullOrWhiteSpace(key) ? "AMap setup required" : "Map details appear in explored cells";
        }

        internal void ViewChanged()
        {
            SetVerticesDirty();
            if (pending == null) readyAfter = Time.unscaledTime + .40f;
        }

        private void Update()
        {
            if (map == null || string.IsNullOrWhiteSpace(key)) return;
            float now = Time.unscaledTime;
            if (now >= checkNetworkAfter)
            {
                checkNetworkAfter = now + 1f;
                UpdateNetwork();
            }
            if (hasRoute == false || pending != null || now < Mathf.Max(readyAfter, retryAfter) ||
                !map.TryGetMapAnchor(coverage, out var anchor)) return;
            // The request targets the viewport's rounded grid center, rather than an exact location fix.
            requestedAnchor = anchor;
            pending = StartCoroutine(LoadMap());
        }

        // GPS can be available with no default Android network. Retry as soon as a route returns.
        private void UpdateNetwork()
        {
            bool online = HasInternetRoute();
            if (hasRoute == online) return;
            hasRoute = online;
            networkSettings.gameObject.SetActive(!online);
            if (!online)
            {
                CancelRequest();
                status.text = basemap != null ? "Map data \u00a9 AMap \u00b7 Offline" : "Offline \u00b7 connect to load AMap";
                return;
            }
            retryAfter = 0;
            status.text = basemap != null ? "Map data \u00a9 AMap" : "Map details appear in explored cells";
        }

        private static bool HasInternetRoute()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
                using var connectivity = activity.Call<AndroidJavaObject>("getSystemService", "connectivity");
                using var network = connectivity.Call<AndroidJavaObject>("getActiveNetwork");
                if (network == null) return false;
                using var capabilities = connectivity.Call<AndroidJavaObject>("getNetworkCapabilities", network);
                using var capabilityType = new AndroidJavaClass("android.net.NetworkCapabilities");
                int internet = capabilityType.GetStatic<int>("NET_CAPABILITY_INTERNET");
                // A reachable regional service does not require Android's public validation endpoint.
                return capabilities?.Call<bool>("hasCapability", internet) ?? false;
            }
            catch (AndroidJavaException) { }
#endif
            return Application.internetReachability != NetworkReachability.NotReachable;
        }

        internal static void OpenNetworkSettings()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
            using var intent = new AndroidJavaObject("android.content.Intent", "android.settings.WIRELESS_SETTINGS");
            activity.Call("startActivity", intent);
#endif
        }

        private IEnumerator LoadMap()
        {
            double gx = (requestedAnchor.x+.5)*CellMeters;
            double gy = (requestedAnchor.y+.5)*CellMeters;
            double longitude = gx/EarthRadius*180/Math.PI;
            double latitude = Math.Atan(Math.Sinh(gy/EarthRadius))*180/Math.PI;
            string coords = string.Format(CultureInfo.InvariantCulture, "{0:F6},{1:F6}", longitude, latitude);
            string credential = UnityWebRequest.EscapeURL(key);
            string gcj = null;
            string failure = "AMap service error";
            if (basemap == null) status.text = "Loading AMap";
            using (request = UnityWebRequest.Get(Api+"assistant/coordinate/convert?locations="+coords+"&coordsys=gps&key="+credential))
            {
                request.timeout = 9;
                yield return request.SendWebRequest();
                if (request.result == UnityWebRequest.Result.Success)
                    gcj = ReadConvertedLocation(request.downloadHandler.text);
                else failure = RequestFailure(request, "coordinate conversion");
            }
            request = null;
            if (gcj != null)
            {
                // A static image is north-up. Center conversion aligns its local Mercator origin to the WGS84 grid.
                const int zoom = 16;
                using (request = UnityWebRequestTexture.GetTexture(Api+"staticmap?location="+gcj+
                    "&zoom="+zoom+"&size="+ImageWidth+"*"+ImageHeight+"&scale=1&key="+credential,true))
                {
                    request.timeout = 9;
                    yield return request.SendWebRequest();
                    if (request.result == UnityWebRequest.Result.Success)
                    {
                        var image=DownloadHandlerTexture.GetContent(request);
                        failure = null;
                        if(basemap!=null)Destroy(basemap);
                        basemap=image;
                        basemap.wrapMode=TextureWrapMode.Clamp;
                        float cellsPerPixel=(float)(2*Math.PI*EarthRadius/(256*(1<<zoom)*CellMeters));
                        var size=new Vector2(image.width,image.height)*cellsPerPixel;
                        coverage=new Rect((Vector2)requestedAnchor-size*.5f,size);
                        SetMaterialDirty();
                        SetVerticesDirty();
                    }
                    else failure = RequestFailure(request, "static image");
                }
            }
            request = null;
            const string source = "Map data \u00a9 AMap";
            status.text = failure == null ? source :
                (basemap != null ? source + " \u00b7 " : "") + failure + " \u00b7 retrying";
            pending = null;
            retryAfter = Time.unscaledTime + 12f;
        }

        private static string RequestFailure(UnityWebRequest response, string stage)
        {
            // Request URLs contain a credential and coordinates. Report only the stage and result enum.
            Debug.LogWarning($"ReWorld AMap {stage}: {response.result}, HTTP {response.responseCode}");
            return response.result == UnityWebRequest.Result.ConnectionError
                ? "Cannot reach AMap" : "AMap service error";
        }

        private static string ReadConvertedLocation(string text)
        {
            try
            {
                var data=JObject.Parse(text);
                if(data.Value<string>("status")!="1")return null;
                var fields=data.Value<string>("locations")?.Split(',');
                if(fields?.Length!=2 ||
                    !double.TryParse(fields[0],NumberStyles.Float,CultureInfo.InvariantCulture,out double lon) ||
                    !double.TryParse(fields[1],NumberStyles.Float,CultureInfo.InvariantCulture,out double lat) ||
                    !(lon>=-180 && lon<=180 && lat>=-85.051129 && lat<=85.051129)) return null;
                return string.Format(CultureInfo.InvariantCulture,"{0:F6},{1:F6}",lon,lat);
            }
            catch (Newtonsoft.Json.JsonException) { return null; }
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            if(basemap==null || map==null)return;
            Rect viewport=rectTransform.rect;
            foreach(var cell in map.Explored)
            {
                var local=map.LocalCell(cell);
                Vector2 a=Vector2.Max(local.min,viewport.min);
                Vector2 b=Vector2.Min(local.max,viewport.max);
                a=Vector2.Max(a,map.GridToLocal(coverage.min));
                b=Vector2.Min(b,map.GridToLocal(coverage.max));
                if(a.x>=b.x || a.y>=b.y)continue;
                var uvA=Uv(a);
                var uvB=Uv(b);
                int start=vh.currentVertCount;
                vh.AddVert(a,Color.white,uvA);
                vh.AddVert(new Vector2(a.x,b.y),Color.white,new Vector2(uvA.x,uvB.y));
                vh.AddVert(b,Color.white,uvB);
                vh.AddVert(new Vector2(b.x,a.y),Color.white,new Vector2(uvB.x,uvA.y));
                vh.AddTriangle(start,start+1,start+2);
                vh.AddTriangle(start,start+2,start+3);
            }
        }

        private Vector2 Uv(Vector2 local)
        {
            var grid=map.LocalToGrid(local)-coverage.min;
            return new Vector2(grid.x/coverage.width,grid.y/coverage.height);
        }

        private void CancelRequest()
        {
            if (pending != null) StopCoroutine(pending);
            request?.Dispose();
            request = null;
            pending = null;
        }

        protected override void OnDisable()
        {
            CancelRequest();
            base.OnDisable();
        }

        protected override void OnDestroy()
        {
            if(basemap!=null)Destroy(basemap);
            base.OnDestroy();
        }
    }
}
