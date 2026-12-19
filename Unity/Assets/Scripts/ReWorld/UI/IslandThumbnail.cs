using System;
using System.Collections.Generic;
using ReWorld.Art;
using ReWorld.World;
using UnityEngine;

namespace ReWorld.UI
{
    /// <summary>Projects committed terrain and prefab meshes into a small, depth-tested Home image.</summary>
    internal static class IslandThumbnail
    {
        private static readonly Vector3 Eye=new Vector3(1,1,-1).normalized;
        private static readonly Vector3 Right=Vector3.Cross(Eye,Vector3.up).normalized;
        private static readonly Vector3 Up=Vector3.Cross(Right,Eye);
        private static readonly Vector3 Light=new Vector3(-.45f,.78f,-.44f).normalized;

        private sealed class Model
        {
            internal readonly Vector3[] points;
            internal readonly Vector3[] normals;
            internal readonly Color32[] colors;
            internal readonly int[] triangles;

            internal Model(Mesh mesh)
            {
                points=mesh.vertices;
                normals=mesh.normals;
                colors=mesh.colors32;
                triangles=mesh.GetTriangles(0);
            }
        }

        internal static void Render(Texture2D image,WorldLayout layout,AssetVisualRegistry art)
        {
            var models=new Dictionary<Mesh,Model>();
            var parts=new List<(Model model,Quaternion rotation,Vector3[] projected)>();
            Vector2 min=Vector2.one*float.PositiveInfinity, max=Vector2.one*float.NegativeInfinity;

            void Add(GameObject prefab,Vector3 position,Quaternion rotation)
            {
                var mesh=prefab?.GetComponent<MeshFilter>()?.sharedMesh;
                if(mesh==null)return;
                if(!models.TryGetValue(mesh,out var model))
                {
                    model=new Model(mesh);
                    models.Add(mesh,model);
                }

                var projected=new Vector3[model.points.Length];
                for(int i=0;i<projected.Length;i++)
                {
                    var p=position+rotation*model.points[i];
                    var xy=new Vector2(Vector3.Dot(p,Right),Vector3.Dot(p,Up));
                    projected[i]=new Vector3(xy.x,xy.y,Vector3.Dot(p,Eye));
                    min=Vector2.Min(min,xy);
                    max=Vector2.Max(max,xy);
                }
                parts.Add((model,rotation,projected));
            }

            foreach(var tile in layout.Tiles)
                Add(art.FindTerrain(tile.Value),WorldLayout.Point(tile.Key),Quaternion.identity);
            foreach(var item in layout.Placements.Values)
            {
                var asset=art.FindAsset(item.AssetId);
                if(asset!=null)
                    Add(asset.prefab,WorldLayout.VisualOrigin(item.Anchor,asset.footprint,item.Turns),WorldLayout.Yaw(item.Turns));
            }

            int width=image.width,height=image.height;
            var pixels=new Color32[width*height];
            var depth=new float[pixels.Length];
            Array.Fill(pixels,new Color32(242,239,229,255));
            Array.Fill(depth,float.NegativeInfinity);
            if(parts.Count>0)
            {
                Vector2 span=max-min, center=(min+max)*.5f;
                float scale=.84f*Mathf.Min(width/Mathf.Max(.1f,span.x),height/Mathf.Max(.1f,span.y));
                bool linear=QualitySettings.activeColorSpace==ColorSpace.Linear;
                foreach(var part in parts)
                {
                    var verts=part.projected;
                    for(int i=0;i<verts.Length;i++)
                    {
                        verts[i].x=(verts[i].x-center.x)*scale+width*.5f;
                        verts[i].y=(verts[i].y-center.y)*scale+height*.5f;
                    }

                    var model=part.model;
                    for(int i=0;i<model.triangles.Length;i+=3)
                    {
                        int index=model.triangles[i];
                        Vector3 normal=part.rotation*model.normals[index];
                        if(Vector3.Dot(normal,Eye)<=0)continue;
                        float light=.72f+.28f*Mathf.Max(0,Vector3.Dot(normal,Light))+.09f*Mathf.Max(0,normal.y);
                        Color shade=(Color)model.colors[index]*light;
                        if(linear)shade=shade.gamma;
                        shade.a=1;
                        DrawTriangle(verts[index],verts[model.triangles[i+1]],verts[model.triangles[i+2]],
                            shade,pixels,depth,width,height);
                    }
                }
            }

            image.SetPixels32(pixels);
            image.Apply(false,false);
        }

        private static float Edge(Vector3 a,Vector3 b,float x,float y)
            => (b.x-a.x)*(y-a.y)-(b.y-a.y)*(x-a.x);

        private static void DrawTriangle(Vector3 a,Vector3 b,Vector3 c,Color32 color,
            Color32[] pixels,float[] depth,int width,int height)
        {
            float area=Edge(a,b,c.x,c.y);
            if(Mathf.Abs(area)<.001f)return;
            int x0=Mathf.Max(0,Mathf.FloorToInt(Mathf.Min(a.x,Mathf.Min(b.x,c.x))));
            int x1=Mathf.Min(width-1,Mathf.CeilToInt(Mathf.Max(a.x,Mathf.Max(b.x,c.x))));
            int y0=Mathf.Max(0,Mathf.FloorToInt(Mathf.Min(a.y,Mathf.Min(b.y,c.y))));
            int y1=Mathf.Min(height-1,Mathf.CeilToInt(Mathf.Max(a.y,Mathf.Max(b.y,c.y))));
            float invArea=1/area;
            for(int y=y0;y<=y1;y++)
                for(int x=x0;x<=x1;x++)
                {
                    float wa=Edge(b,c,x+.5f,y+.5f)*invArea;
                    float wb=Edge(c,a,x+.5f,y+.5f)*invArea;
                    float wc=1-wa-wb;
                    if(wa<0 || wb<0 || wc<0)continue;
                    float z=wa*a.z+wb*b.z+wc*c.z;
                    int i=y*width+x;
                    if(z<=depth[i])continue;
                    depth[i]=z;
                    pixels[i]=color;
                }
        }
    }
}
