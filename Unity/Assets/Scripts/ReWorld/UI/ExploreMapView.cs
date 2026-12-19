using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ReWorld.UI
{
    /// <summary>Draws the viewport as one small mesh. The provider remains the authority for visited regions.</summary>
    public sealed class ExploreMapView : Graphic, IPointerDownHandler, IPointerUpHandler, IPointerExitHandler, IDragHandler, IScrollHandler
    {
        private readonly HashSet<Vector2Int> explored=new();
        private readonly Dictionary<int,Vector2> pointers=new();
        private Vector2 center;
        private Vector2Int? current;
        private float unit=34;
        private bool centered;
        private RectTransform marker;
        private AmapReveal reveal;
        internal IEnumerable<Vector2Int> Explored=>explored;
        internal bool HasViewport=>centered;

        internal void Configure(Text status, Button networkSettings)
        {
            if(status!=null)
            {
                var imagery=UiKit.Rect(transform,"AMap imagery");
                UiKit.Fill(imagery);
                reveal=imagery.gameObject.AddComponent<AmapReveal>();
                reveal.Bind(this,status,networkSettings);
            }
            // A small rounded marker stays readable without covering streets and labels.
            marker=UiKit.Rect(transform,"Current position marker");
            UiKit.Anchor(marker,new Vector2(.5f,.5f),new Vector2(.5f,.5f),Vector2.zero,Vector2.zero);
            UiKit.Surface(marker,Color.white,false,true);
            var ink=UiKit.Rect(marker,"Marker center");
            UiKit.Anchor(ink,Vector2.zero,Vector2.one,new Vector2(1.5f,1.5f),new Vector2(-1.5f,-1.5f));
            UiKit.Surface(ink,UiKit.MapCurrent,false,true);
            marker.gameObject.SetActive(false);
        }

        internal Vector2 GridToLocal(Vector2 point)=>rectTransform.rect.center+(point-center)*unit;
        internal Vector2 LocalToGrid(Vector2 point)=>center+(point-rectTransform.rect.center)/unit;

        internal Rect LocalCell(Vector2Int cell)
        {
            float radius=unit*.5f-1f;
            return new Rect(GridToLocal(cell)-Vector2.one*radius,Vector2.one*(2*radius));
        }

        internal bool TryGetMapAnchor(Rect coverage,out Vector2Int anchor)
        {
            // Center the image on the rounded viewport so one frame covers all visible explored cells.
            anchor=Vector2Int.RoundToInt(center);
            var viewport=rectTransform.rect;
            foreach(var point in explored)
            {
                if(!viewport.Overlaps(LocalCell(point)))continue;
                var corner=(Vector2)point-new Vector2(.48f,.48f);
                if(coverage.width<=0 || !coverage.Contains(corner) ||
                    !coverage.Contains(corner+Vector2.one*.96f))return true;
            }
            return false;
        }

        private void RefreshViewport()
        {
            SetVerticesDirty();
            reveal?.ViewChanged();
            if(marker==null)return;
            float size=Mathf.Clamp(unit*.23f,5f,11f);
            var viewport=rectTransform.rect;
            var local=current.HasValue?GridToLocal(current.Value):Vector2.zero;
            var extents=Vector2.one*(size*.5f);
            bool visible=current.HasValue && viewport.Contains(local-extents) && viewport.Contains(local+extents);
            marker.gameObject.SetActive(visible);
            if(visible)
            {
                marker.sizeDelta=Vector2.one*size;
                marker.anchoredPosition=local-viewport.center;
            }
        }

        protected override void OnRectTransformDimensionsChange()
        {
            base.OnRectTransformDimensionsChange();
            RefreshViewport();
        }

        public static bool TryRegion(string wire,out Vector2Int cell)
        {
            cell=default;
            if(string.IsNullOrEmpty(wire)) return false;
            var values=wire.Split(':');
            if(values.Length!=3 || values[0]!="grid-v1" || !int.TryParse(values[1],out int x) ||
                !int.TryParse(values[2],out int y) || Mathf.Abs((float)x)>500000 || Mathf.Abs((float)y)>500000) return false;
            cell=new Vector2Int(x,y);return true;
        }

        public JObject Window()
        {
            if(!centered) return null;
            var r=rectTransform.rect;
            int w=Mathf.Clamp(Mathf.CeilToInt(r.width/(unit*2))+1,1,10);
            int h=Mathf.Clamp(Mathf.CeilToInt(r.height/(unit*2))+1,1,10);
            var anchor=Vector2Int.RoundToInt(center);
            return new JObject {["minX"]=anchor.x-w,["maxX"]=anchor.x+w,["minY"]=anchor.y-h,["maxY"]=anchor.y+h};
        }

        public void Display(JObject snapshot,bool showCurrent)
        {
            if(snapshot==null)return;
            current=showCurrent && TryRegion(snapshot.Value<string>("currentRegionId"),out var cell)?cell:null;
            explored.Clear();
            if(snapshot["records"] is JArray records)
                foreach(JObject record in records)
                    if(TryRegion(record.Value<string>("regionId"),out var point))explored.Add(point);
            if(!centered)
            {
                if(current.HasValue) {center=current.Value;centered=true;}
                else foreach(var visited in explored){center=visited;centered=true;break;}
            }
            RefreshViewport();
        }

        public void Recenter()
        {
            if(!current.HasValue)return;
            center=current.Value;centered=true;RefreshViewport();
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            Rect rect=rectTransform.rect;
            Quad(vh,rect.min,rect.max,UiKit.Soft);
            if(!centered)
            {
                // The empty state shows a neutral grid without suggesting a real position.
                const float pitch=19;
                Color32 dot=Color32s(196,211,195);
                for(float y=rect.yMin+pitch;y<rect.yMax;y+=pitch)
                    for(float x=rect.xMin+pitch;x<rect.xMax;x+=pitch)
                        Quad(vh,new Vector2(x-1,y-1),new Vector2(x+1,y+1),dot);
                return;
            }
            int minX=Mathf.FloorToInt(center.x-rect.width/(2*unit));
            int minY=Mathf.FloorToInt(center.y-rect.height/(2*unit));
            int maxX=Mathf.CeilToInt(center.x+rect.width/(2*unit));
            int maxY=Mathf.CeilToInt(center.y+rect.height/(2*unit));
            for(int y=minY;y<=maxY;y++)
                for(int x=minX;x<=maxX;x++)
                {
                    var coord=new Vector2Int(x,y);
                    Rect box=LocalCell(coord);
                    Color32 tone=explored.Contains(coord)?UiKit.MapExplored:UiKit.MapFog;
                    Quad(vh,Vector2.Max(rect.min,box.min),Vector2.Min(rect.max,box.max),tone);
                }
        }

        private static Color32 Color32s(byte r,byte g,byte b)=>new Color32(r,g,b,255);
        private static void Quad(VertexHelper vh,Vector2 a,Vector2 b,Color32 color)
        {
            if(a.x>=b.x || a.y>=b.y)return;
            int i=vh.currentVertCount;
            vh.AddVert(a,color,Vector2.zero);vh.AddVert(new Vector2(a.x,b.y),color,Vector2.zero);
            vh.AddVert(b,color,Vector2.zero);vh.AddVert(new Vector2(b.x,a.y),color,Vector2.zero);
            vh.AddTriangle(i,i+1,i+2);vh.AddTriangle(i,i+2,i+3);
        }

        public void OnPointerDown(PointerEventData e)
        {
            if(Local(e,out var point))pointers[e.pointerId]=point;
        }

        public void OnPointerUp(PointerEventData e)=>pointers.Remove(e.pointerId);
        public void OnPointerExit(PointerEventData e){if(!e.dragging)pointers.Remove(e.pointerId);}
        protected override void OnDisable(){pointers.Clear();base.OnDisable();}

        public void OnDrag(PointerEventData e)
        {
            if(!centered || !pointers.TryGetValue(e.pointerId,out var prior) || !Local(e,out var point))return;
            foreach(var other in pointers)
            {
                if(other.Key==e.pointerId)continue;
                float earlier=(prior-other.Value).magnitude;
                float now=(point-other.Value).magnitude;
                if(earlier>4 && now>4)Zoom(now/earlier,(point+other.Value)*.5f);
                break;
            }
            if(pointers.Count==1)center-=(point-prior)/unit;
            center=new Vector2(Mathf.Clamp(center.x,-220000,220000),Mathf.Clamp(center.y,-220000,220000));
            pointers[e.pointerId]=point;
            RefreshViewport();
        }

        public void OnScroll(PointerEventData e)
        {
            if(centered && Local(e,out var local))Zoom(e.scrollDelta.y>=0?1.16f:.86f,local);
        }

        private bool Local(PointerEventData e,out Vector2 point) =>
            RectTransformUtility.ScreenPointToLocalPointInRectangle(rectTransform,e.position,e.pressEventCamera,out point);

        private void Zoom(float factor,Vector2 at)
        {
            Vector2 position=at-rectTransform.rect.center;
            Vector2 anchor=center+position/unit;
            unit=Mathf.Clamp(unit*factor,Mathf.Max(22,Mathf.Max(rectTransform.rect.width,rectTransform.rect.height)/17),90);
            center=anchor-position/unit;RefreshViewport();
        }
    }
}
