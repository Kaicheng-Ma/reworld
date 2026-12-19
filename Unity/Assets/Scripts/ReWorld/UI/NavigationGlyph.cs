using UnityEngine;
using UnityEngine.UI;

namespace ReWorld.UI
{
    /// <summary>Small outline icons for the four labeled navigation destinations.</summary>
    internal sealed class NavigationGlyph : Graphic
    {
        private int shape;
        private static readonly float[][][] Paths=
        {
            new[] {new[]{2f,10f,10f,17f,18f,10f},new[]{4f,10f,4f,3f,8f,3f,8f,8f,12f,8f,12f,3f,16f,3f,16f,10f}},
            new[] {new[]{10f,17f,15f,15f,18f,10f,15f,5f,10f,3f,5f,5f,2f,10f,5f,15f,10f,17f},
                new[]{13f,13f,11f,9f,7f,7f,9f,11f,13f,13f}},
            new[] {new[]{4f,16f,16f,16f,16f,5f,7f,5f,4f,3f,4f,16f},new[]{7f,12f,13f,12f},new[]{7f,9f,13f,9f}},
            new[] {new[]{5f,16f,16f,16f,16f,3f,5f,3f,4f,4f,4f,15f,5f,16f},new[]{7f,16f,7f,3f},
                new[]{10f,12f,13f,12f},new[]{10f,9f,13f,9f}}
        };

        internal void SetShape(int index){shape=Mathf.Clamp(index,0,Paths.Length-1);SetVerticesDirty();}

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            Rect r=rectTransform.rect;
            Vector2 Map(float x,float y)=>r.min+new Vector2(x*r.width/20f,y*r.height/20f);
            foreach(var path in Paths[shape])
                for(int i=2;i<path.Length;i+=2)
                {
                    Vector2 from=Map(path[i-2],path[i-1]),to=Map(path[i],path[i+1]);
                    Vector2 along=(to-from).normalized*.38f;
                    Vector2 across=new Vector2(-along.y,along.x)*1.65f;
                    from-=along;to+=along;
                    int vertex=mesh.currentVertCount;
                    mesh.AddVert(from-across,color,Vector2.zero);
                    mesh.AddVert(from+across,color,Vector2.zero);
                    mesh.AddVert(to+across,color,Vector2.zero);
                    mesh.AddVert(to-across,color,Vector2.zero);
                    mesh.AddTriangle(vertex,vertex+1,vertex+2);
                    mesh.AddTriangle(vertex,vertex+2,vertex+3);
                }
        }
    }
}
