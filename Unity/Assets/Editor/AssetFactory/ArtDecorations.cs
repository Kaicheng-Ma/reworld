using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using static ReWorld.Art.Editor.FacetMesh;
using Object = UnityEngine.Object;

namespace ReWorld.Art.Editor
{
    public static partial class ArtFactory
    {
        private static Vector3 P(float x,float y,float z)=>new Vector3(x,y,z);

        private static AssetVisualRegistry.Effect[] GenerateEffects(Output output)
        {
            var list=new List<AssetVisualRegistry.Effect>();
            foreach(string id in new[]{"BUTTERFLY","BIRD","RIPPLE","RESTING","SNOW","FISH"})
            {
                var root=new GameObject(id);
                var moving=new List<Transform>(); var wings=new List<Transform>();
                LocalArtMotion.Motion motion=LocalArtMotion.Motion.Hover;
                int limit=id=="BIRD"?2:id=="SNOW"?2:3;
                try
                {
                    GameObject Piece(string name,FacetMesh m,Transform parent)
                    {
                        string unique=id.ToLowerInvariant()+"_"+name;
                        return Visual(name,StableAsset(m.Build(unique),Root+"/Meshes/"+unique+".asset"),output.Material,parent);
                    }
                    switch(id)
                    {
                        case "BUTTERFLY":
                        case "BIRD":
                            bool bird=id=="BIRD";
                            var body=new FacetMesh();
                            body.Orb(Vector3.zero,bird?P(.052f,.055f,.14f):P(.023f,.027f,.079f),Hex(bird?"D6A47E":"63546D"),7,4);
                            body.Orb(P(0,bird?.057f:.011f,bird?.092f:.055f),bird?P(.048f,.047f,.051f):P(.020f,.020f,.028f),Hex(bird?"F0CE9A":"67536F"),7,3);
                            if(bird)
                            {
                                body.Tube(P(0,.052f,.13f),P(0,.045f,.194f),.031f,0,Hex("D8905D"),5);
                                body.Orb(P(0,.012f,-.12f),P(.045f,.020f,.078f),Hex("829E8D"),6,3);
                            }
                            var core=Piece("body",body,root.transform);
                            core.transform.localPosition=P(0,bird?.93f:.38f,0);
                            moving.Add(core.transform);
                            for(int side=-1;side<=1;side+=2)
                            {
                                var geometry=new FacetMesh();
                                if(bird)
                                    geometry.Orb(P(side*.101f,.006f,-.017f),P(.137f,.026f,.081f),Hex("81998D"),7,3);
                                else
                                {
                                    geometry.Orb(P(side*.078f,.008f,.036f),P(.084f,.012f,.068f),Hex("D5A8CE"),8,3);
                                    geometry.Orb(P(side*.059f,.007f,-.032f),P(.058f,.014f,.048f),Hex("B98BB8"),7,3);
                                    geometry.Orb(P(side*.106f,.019f,.049f),P(.021f,.005f,.022f),Hex("F5D2A6"),6,3);
                                }
                                wings.Add(Piece(side<0?"left":"right",geometry,core.transform).transform);
                            }
                            break;
                        case "RIPPLE":
                            motion=LocalArtMotion.Motion.Ripple;
                            for(int j=0;j<2;j++)
                            {
                                var geometry=new FacetMesh();
                                geometry.Ring(P(0,.011f+j*.002f,0),.20f+j*.11f,.15f+j*.081f,.012f,Hex("C7E7E2"),24,1,19);
                                moving.Add(Piece("ring"+j,geometry,root.transform).transform);
                            }
                            break;
                        case "FISH":
                            motion=LocalArtMotion.Motion.Fish;
                            var fish=new FacetMesh();
                            fish.Orb(Vector3.zero,P(.058f,.034f,.112f),Hex("DC9C76"),7,4);
                            fish.Out(P(0,0,-.082f),P(.067f,0,-.181f),P(-.067f,0,-.181f),Vector3.up,Hex("EDBE8C"));
                            fish.Orb(P(.026f,.014f,.078f),P(.010f,.010f,.012f),Hex("645451"),6,3);
                            moving.Add(Piece("body",fish,root.transform).transform);
                            break;
                        case "SNOW":
                        case "RESTING":
                            bool snow=id=="SNOW";
                            motion=snow?LocalArtMotion.Motion.Snow:LocalArtMotion.Motion.Hover;
                            var speck=new FacetMesh();
                            speck.Orb(Vector3.zero,snow?P(.023f,.023f,.023f):P(.028f,.039f,.027f),
                                Hex(snow?"EDF5F1":"F3D391"),5,3);
                            var mesh=StableAsset(speck.Build(id+"_dot"),Root+"/Meshes/"+id.ToLowerInvariant()+"_dot.asset");
                            int amount=snow?12:5;
                            for(int i=0;i<amount;i++)
                            {
                                float rad=snow?.48f:.30f;
                                var go=Visual("Speck "+i,mesh,output.Material,root.transform);
                                go.transform.localPosition=P(Mathf.Cos(i*2.39996f)*rad,(snow?.73f:.16f)+(i%4)*.073f,
                                    Mathf.Sin(i*2.39996f)*rad);
                                go.transform.localScale=Vector3.one*(.58f+.12f*(i%4));
                                moving.Add(go.transform);
                            }
                            break;
                    }
                    var driver=root.AddComponent<LocalArtMotion>();
                    driver.motion=motion;driver.pieces=moving.ToArray();driver.wings=wings.ToArray();
                    var prefab=PrefabUtility.SaveAsPrefabAsset(root,Root+"/Effects/"+id.ToLowerInvariant()+".prefab");
                    if(prefab==null) throw new InvalidOperationException("Effect prefab could not be saved: "+id);
                    list.Add(new AssetVisualRegistry.Effect { effectId=id,prefab=prefab,instanceLimit=limit,
                        activityBounds=new Bounds(new Vector3(0,id=="BIRD"?.8f:.46f,0),new Vector3(1.48f,1.27f,1.48f)) });
                }
                finally {Object.DestroyImmediate(root);}
            }
            return list.ToArray();
        }

        private static AssetVisualRegistry.Icon[] GenerateIcons()
        {
            var ids=new[]{"FLORA","AQUA","TERRA","SKY","LIFE","CULTURE","VITALITY","LAND","BLUEPRINT"};
            var tones=new[]{"78AC80","79A8C9","B9A188","DFBD79","B1A0CF","C38D7D","8BB68E","BA9274","87A7BB"};
            var icons=new AssetVisualRegistry.Icon[ids.Length];
            for (int i=0;i<ids.Length;i++)
            {
                string path=Root+"/Icons/"+ids[i].ToLowerInvariant()+".png";
                WriteBytes(path,ResourceIcon(ids[i],Hex(tones[i])));
                icons[i]=new AssetVisualRegistry.Icon {id=ids[i],sprite=ImportSprite(path)};
            }
            return icons;
        }

        private static byte[] ResourceIcon(string id,Color color)
        {
            var shapes=new List<(Vector2[] points,Color color)>();
            Vector2 Q(float x,float y)=>new Vector2(x,y);
            void Poly(Color tint,params Vector2[] points)=>shapes.Add((points,tint));
            void Line(Color tint,Vector2 a,Vector2 b,float w=.038f)
            {
                var n=Vector2.Perpendicular((b-a).normalized)*w*.5f;
                Poly(tint,a+n,b+n,b-n,a-n);
            }
            void Circle(Color tint,float x,float y,float r)
            {
                var points=new Vector2[20];
                for(int i=0;i<points.Length;i++) points[i]=Q(x+Mathf.Cos(i*.314159f)*r,y+Mathf.Sin(i*.314159f)*r);
                Poly(tint,points);
            }
            Color ink=Hex("364A45"); Color pale=Hex("FFF6DC");
            if(id=="LAND")
            {
                Poly(ink,Q(.06f,.50f),Q(.50f,.82f),Q(.94f,.50f),Q(.94f,.30f),Q(.50f,.09f),Q(.06f,.30f));
                Poly(color,Q(.09f,.48f),Q(.50f,.73f),Q(.90f,.48f),Q(.90f,.32f),Q(.50f,.13f),Q(.09f,.32f));
                Poly(Hex("C3CEA2"),Q(.099f,.50f),Q(.50f,.78f),Q(.90f,.50f),Q(.50f,.29f));
                Line(ink,Q(.50f,.78f),Q(.50f,.29f),.025f); Line(ink,Q(.10f,.50f),Q(.90f,.50f),.025f);
            }
            else if(id=="BLUEPRINT")
            {
                Poly(ink,Q(.14f,.18f),Q(.14f,.81f),Q(.83f,.81f),Q(.89f,.74f),Q(.89f,.23f),Q(.82f,.17f));
                Poly(color,Q(.175f,.20f),Q(.175f,.78f),Q(.81f,.78f),Q(.85f,.73f),Q(.85f,.22f));
                foreach(float t in new[]{.33f,.44f,.55f,.66f})
                {
                    Line(Hex("C8DEE4"),Q(t,.27f),Q(t,.70f),.008f);
                    Line(Hex("C8DEE4"),Q(.24f,t),Q(.77f,t),.008f);
                }
                var a=Q(.31f,.36f);var b=Q(.69f,.36f);var c=Q(.69f,.64f);var d=Q(.31f,.64f);
                Line(pale,a,b);Line(pale,b,c);Line(pale,c,d);Line(pale,d,a);Line(pale,Q(.47f,.36f),Q(.47f,.51f));
            }
            else
            {
                Poly(ink,Q(.50f,.965f),Q(.87f,.706f),Q(.84f,.293f),Q(.50f,.045f),Q(.16f,.293f),Q(.13f,.706f));
                Poly(color,Q(.50f,.923f),Q(.834f,.69f),Q(.804f,.313f),Q(.50f,.092f),Q(.192f,.313f),Q(.167f,.69f));
                Poly(Color.Lerp(color,pale,.45f),Q(.50f,.923f),Q(.168f,.69f),Q(.292f,.61f),Q(.50f,.78f),Q(.70f,.62f),Q(.834f,.69f));
                Poly(Color.Lerp(color,ink,.25f),Q(.192f,.314f),Q(.296f,.408f),Q(.50f,.235f),Q(.70f,.401f),Q(.804f,.313f),Q(.50f,.092f));
                switch(id)
                {
                    case "FLORA":
                        Poly(pale,Q(.355f,.32f),Q(.32f,.51f),Q(.398f,.645f),Q(.69f,.72f),Q(.673f,.51f),Q(.551f,.37f));
                        Line(ink,Q(.38f,.30f),Q(.61f,.62f),.034f);
                        break;
                    case "AQUA":
                        Poly(pale,Q(.50f,.73f),Q(.352f,.53f),Q(.328f,.433f),Q(.367f,.343f),Q(.50f,.302f),
                            Q(.636f,.343f),Q(.674f,.433f),Q(.65f,.53f));
                        Line(color,Q(.399f,.423f),Q(.44f,.372f),.026f); break;
                    case "TERRA":
                        Poly(pale,Q(.259f,.365f),Q(.46f,.675f),Q(.555f,.527f),Q(.641f,.624f),Q(.755f,.365f));
                        Poly(color,Q(.406f,.594f),Q(.46f,.675f),Q(.516f,.59f),Q(.469f,.612f)); break;
                    case "SKY":
                        Circle(pale,.50f,.53f,.115f);
                        for(int i=0;i<8;i++)
                        {
                            float a=i*.785398f;
                            Line(pale,Q(.50f+Mathf.Cos(a)*.14f,.53f+Mathf.Sin(a)*.14f),Q(.50f+Mathf.Cos(a)*.20f,.53f+Mathf.Sin(a)*.20f));
                        }
                        break;
                    case "LIFE":
                        for(int i=0;i<4;i++) Circle(pale,.342f+i*.103f,.599f+(i==1||i==2?.062f:0),.059f);
                        Poly(pale,Q(.34f,.45f),Q(.391f,.54f),Q(.50f,.57f),Q(.60f,.54f),Q(.658f,.45f),Q(.603f,.355f),Q(.50f,.378f),Q(.394f,.355f));
                        break;
                    case "CULTURE":
                        Poly(pale,Q(.278f,.54f),Q(.499f,.728f),Q(.725f,.54f),Q(.665f,.54f),Q(.665f,.347f),
                            Q(.56f,.347f),Q(.56f,.481f),Q(.44f,.481f),Q(.44f,.347f),Q(.335f,.347f),Q(.335f,.54f));
                        break;
                    case "VITALITY":
                        Poly(pale,Q(.494f,.322f),Q(.30f,.51f),Q(.301f,.62f),Q(.407f,.679f),Q(.494f,.619f),
                            Q(.59f,.679f),Q(.697f,.62f),Q(.696f,.51f));
                        break;
                }
            }
            const int side=144;
            var image=new Texture2D(side,side,TextureFormat.RGBA32,false);
            try
            {
                var data=new Color32[side*side];
                for(int y=0;y<side;y++)
                    for(int x=0;x<side;x++)
                    {
                        var blended=Color.clear; float alpha=0f;
                        for(int v=0;v<2;v++) for(int u=0;u<2;u++)
                        {
                            var sample=Q((x+.25f+.5f*u)/side,(y+.25f+.5f*v)/side);
                            for(int s=shapes.Count-1;s>=0;s--)
                                if(Inside(sample,shapes[s].points)) {blended+=shapes[s].color; alpha++; break;}
                        }
                        if(alpha>0){blended/=alpha; blended.a=alpha/4;}
                        data[y*side+x]=blended;
                    }
                image.SetPixels32(data); image.Apply();
                return image.EncodeToPNG();
            }
            finally {Object.DestroyImmediate(image);}
        }

        private static bool Inside(Vector2 sample,Vector2[] points)
        {
            bool result=false;
            for(int i=0,j=points.Length-1;i<points.Length;j=i++)
            {
                var a=points[i];var b=points[j];
                if((a.y>sample.y)!=(b.y>sample.y) && sample.x<(b.x-a.x)*(sample.y-a.y)/(b.y-a.y)+a.x)
                    result=!result;
            }
            return result;
        }
    }
}
