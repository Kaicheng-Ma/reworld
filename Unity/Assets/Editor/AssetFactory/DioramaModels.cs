using System;
using Newtonsoft.Json.Linq;
using UnityEngine;
using static ReWorld.Art.Editor.FacetMesh;

namespace ReWorld.Art.Editor
{
    /// <summary>Original, low-poly models all use meters and the anchor tile center at floor height.</summary>
    internal sealed class DioramaModels
    {
        internal readonly Color Cream, Sage, Deep, Brown, Blue, Pale;
        private static readonly Color Bark = Hex("756254"), Wood = Hex("A47759"), Tan = Hex("D5B290"),
            Moss = Hex("8DA66D"), Mint = Hex("B5C898"), Fern = Hex("54745C"), Gold = Hex("F3C86F"),
            Rose = Hex("D5887E"), Pink = Hex("E6A9A0"), Plum = Hex("A58BB1"), Snow = Hex("F0F5ED"),
            Ice = Hex("BCDDE4"), Ore = Hex("818D94"), Dark = Hex("505F63"), Water = Hex("79B2C3"),
            WaterDeep = Hex("53929F"), Rim = Hex("B4C7C4");

        internal DioramaModels(JObject palette)
        {
            Cream = Hex(palette.Value<string>("cream")); Pale = Hex(palette.Value<string>("paleGreen"));
            Sage = Hex(palette.Value<string>("sage")); Deep = Hex(palette.Value<string>("deepSage"));
            Brown = Hex(palette.Value<string>("warmBrown")); Blue = Hex(palette.Value<string>("softBlue"));
        }

        private static Vector3 P(float x, float y, float z) => new Vector3(x, y, z);
        private static Vector3 V(float x, float y, float z) => new Vector3(x, y, z);

        internal Mesh Asset(string id, Vector2Int footprint)
        {
            var mesh = new FacetMesh();
            mesh.At(P((footprint.x - 1) * .5f, 0, (footprint.y - 1) * .5f), 0, () =>
            {
                switch (id)
                {
                    case "broadleaf_tree": Broadleaf(mesh, 1); break;
                    case "pine_tree": Fir(mesh, 1, false, false); break;
                    case "flower_bed": Flowers(mesh, 1); break;
                    case "little_pond": Pond(mesh, 1, false); break;
                    case "rock_cluster": Stones(mesh, 1); break;
                    case "wooden_cabin": Cabin(mesh, 1, false); break;
                    case "birdhouse": Birdhouse(mesh); break;
                    case "starlight_lantern": Lantern(mesh, 1, false); break;
                    case "garden_bench": Bench(mesh, 1); break;
                    case "emerald_falls": Falls(mesh); break;
                    case "butterfly_sanctuary": Sanctuary(mesh); break;
                    case "world_tree": WorldTree(mesh); break;
                    case "snowpine": Fir(mesh, 1, true, false); break;
                    case "winter_lantern": Lantern(mesh, 1, true); break;
                    case "crystal_lake": Pond(mesh, 2.04f, true); break;
                    case "festive_tree": Fir(mesh, 1, true, true); break;
                    case "winter_wonderland": Wonderland(mesh); break;
                    default: throw new InvalidOperationException("No visual recipe for " + id);
                }
            });
            return mesh.Build(id);
        }

        internal Mesh Tile(string kind)
        {
            var m = new FacetMesh();
            Color surface = kind switch
            {
                "grass" => Sage, "soil" => Brown, "sand" => Hex("DCC496"), "rock" => Rim,
                "water" => Blue, "frost" => Snow, _ => throw new ArgumentOutOfRangeException(nameof(kind))
            };
            m.Box(P(0, -.208f, 0), V(.998f, .184f, .998f), Hex("9A806B"));
            m.Box(P(0, -.099f, 0), V(.998f, .034f, .998f), Brown);
            m.Box(P(0, -.041f, 0), V(.998f, .082f, .998f), surface);
            if (kind == "water")
            {
                // An inset water plane keeps the narrow diorama edge and uses the same surface motion as the ponds.
                m.OnSurface(p => new Vector4(p.x / .499f, p.z / .499f, 1, .85f), () =>
                    m.Quad(P(-.499f,.002f,-.499f), P(.499f,.002f,-.499f), P(.499f,.002f,.499f),
                        P(-.499f,.002f,.499f), Vector3.up, Water));
                m.Ring(P(.11f, .004f, -.08f), .26f, .17f, .005f, Hex("9AC5C7"), 18, 4, 5);
            }
            else
            {
                var rng = new System.Random(171);
                for (int i = 0; i < 7; i++)
                {
                    float x = (float)(rng.NextDouble() - .5) * .87f, z = (float)(rng.NextDouble() - .5) * .87f;
                    Color fleck = Color.Lerp(surface, i % 2 == 0 ? Cream : Deep, .14f);
                    m.Triangle(P(x, .0015f, z), P(x + .028f, .0015f, z + .041f), P(x + .052f, .0015f, z - .014f), fleck);
                }
            }
            return m.Build("tile_" + kind);
        }

        internal Mesh Platform(float size)
        {
            var m = new FacetMesh();
            float center = (size - 1) * .5f;
            m.Box(P(center, -.329f, center), V(size + .23f, .07f, size + .23f), Hex("B79B80"));
            m.Box(P(center, -.265f, center), V(size + .11f, .06f, size + .11f), Hex("D4BA98"));
            return m.Build("island_platform_" + size);
        }

        private void Stone(FacetMesh m, float x, float y, float z, Vector3 size, int seed, Color tint)
        {
            m.At(P(x, y, z), seed * 37 % 360, () => m.Orb(Vector3.zero, size, tint, 7, 3, new System.Random(seed)));
        }

        private void Broadleaf(FacetMesh m, float s)
        {
            m.Tube(P(0, .006f, 0), P(-.015f, .75f*s, .02f), .096f*s, .056f*s, Bark);
            m.Tube(P(0, .42f*s, 0), P(.24f*s, .88f*s, .06f*s), .053f*s, .024f*s, Wood, 5);
            m.Tube(P(0, .51f*s, 0), P(-.23f*s, .89f*s, .16f*s), .047f*s, .019f*s, Wood, 5);
            m.Orb(P(0, .97f*s, 0), V(.37f,.40f,.34f)*s, Deep, 9, 5, new System.Random(18));
            m.Orb(P(-.19f*s, .98f*s, .13f*s), V(.26f,.28f,.27f)*s, Sage, 8, 4, new System.Random(35));
            m.Orb(P(.18f*s, 1.01f*s, -.09f*s), V(.27f,.31f,.25f)*s, Moss, 8, 4);
            m.Orb(P(-.05f*s, 1.24f*s, .01f*s), V(.25f,.24f,.25f)*s, Mint, 8, 4);
            for (int i = 0; i < 4; i++)
            {
                float a = i * Mathf.PI * .5f + .22f;
                m.Tube(P(0, .085f*s, 0), P(Mathf.Cos(a)*.23f*s, .023f*s, Mathf.Sin(a)*.23f*s), .055f*s, .016f*s, Bark, 5);
            }
        }

        private void Fir(FacetMesh m, float s, bool snow, bool festive)
        {
            m.Tube(P(0,.004f,0), P(0,.51f*s,0), .067f*s, .043f*s, Bark);
            for (int i = 0; i < 4; i++)
            {
                float y = (.15f + .288f*i)*s, radius = (.412f - .079f*i)*s;
                Color green = Color.Lerp(Fern, Sage, .16f + i*.18f);
                m.Tube(P(0, y, 0), P(0, y + .55f*s, 0), radius, .016f*s, green, 9);
                if (snow)
                    m.Tube(P(0, y + .11f*s, 0), P(0, y + .56f*s, 0), radius*.86f, .012f*s,
                        i % 2 == 0 ? Snow : Ice, 9);
                if (!festive) continue;
                for (int j = 0; j < 7; j++)
                {
                    float angle = (j * 6.283185f / 7 + i*.52f);
                    float rad = radius * .87f;
                    m.Orb(P(Mathf.Cos(angle)*rad, y + .12f*s, Mathf.Sin(angle)*rad), V(.04f,.046f,.04f)*s,
                        j%3==0 ? Gold : j%3==1 ? Rose : Blue, 6, 3);
                }
            }
            if (festive)
            {
                var center = P(0, 1.62f*s, 0);
                for(int i=0;i<10;i++)
                {
                    Vector3 Point(int j)
                    {
                        float a = Mathf.PI * .5f + j * Mathf.PI / 5;
                        float dist = (j%2==0 ? .13f : .054f)*s;
                        return center + P(Mathf.Cos(a)*dist,Mathf.Sin(a)*dist,0);
                    }
                    var a = Point(i); var b = Point(i+1);
                    m.Out(center + Vector3.back*.015f, a, b, Vector3.back, Gold);
                    m.Out(center + Vector3.forward*.015f, a, b, Vector3.forward, Gold);
                }
            }
        }

        private void Flowers(FacetMesh m, float s)
        {
            m.Orb(P(0,.032f*s,0), V(.39f,.039f,.34f)*s, Brown, 12, 3);
            m.Orb(P(0,.045f*s,0), V(.37f,.037f,.321f)*s, Moss, 12, 3);
            for (int i=0;i<5;i++)
            {
                float angle = i*1.26f+.3f;
                m.Orb(P(.32f*Mathf.Cos(angle)*s,.059f*s,.27f*Mathf.Sin(angle)*s),
                    V(.048f,.013f,.029f)*s,i%2==0?Fern:Mint,5,3);
            }
            var random = new System.Random(374);
            for(int i=0;i<9;i++)
            {
                float a = i * 2.39996f, distance = Mathf.Sqrt(i / 9f)*.30f*s;
                float h = (.19f+(float)random.NextDouble()*.13f)*s;
                Flower(m, Mathf.Cos(a)*distance, Mathf.Sin(a)*distance, h, s,
                    new[] {Pink, Gold, Plum, Cream, Rose}[i%5]);
            }
        }

        private void Flower(FacetMesh m, float x, float z, float h, float s, Color petal)
        {
            var center = P(x,h,z);
            m.Tube(P(x,.025f*s,z), center, .015f*s, .010f*s, Fern, 5);
            m.Orb(P(x+.038f*s,h*.59f,z), V(.065f,.018f,.029f)*s, Moss, 6, 3);
            for(int j = 0; j < 5; j++)
            {
                float a = j * Mathf.PI*2/5;
                m.At(center, 72*j, () => m.Orb(P(.045f*s,.008f*s,0), V(.040f,.017f,.029f)*s, petal, 5, 3));
            }
            m.Orb(center + Vector3.up*.022f*s, V(.029f,.016f,.029f)*s, Gold, 6, 3);
        }

        private void Stones(FacetMesh m, float s)
        {
            Stone(m,-.13f*s,.16f*s,-.05f*s,V(.26f,.20f,.22f)*s,7,Ore);
            Stone(m,.19f*s,.10f*s,.05f*s,V(.22f,.14f,.25f)*s,3,Hex("A7AAA2"));
            Stone(m,-.23f*s,.066f*s,.22f*s,V(.15f,.085f,.17f)*s,5,Dark);
            Stone(m,.10f*s,.071f*s,-.22f*s,V(.17f,.09f,.13f)*s,9,Moss);
            m.Orb(P(-.146f*s,.29f*s,-.053f*s),V(.15f,.036f,.11f)*s,Sage,7,3);
        }

        private void Pond(FacetMesh m, float s, bool frozen)
        {
            m.Orb(P(0,.043f*s,0), V(.452f,.059f,.373f)*s, frozen ? Snow : Moss, 18, 4);
            float y = .105f*s;
            if (frozen)
            {
                // Solid ice along the shore and an open, quieter blue center.
                WaterDisc(m, P(0,y,0), .394f*s,.31f*s, Ice, Ice, 0, 0);
                WaterDisc(m, P(.011f*s,y+.003f*s,-.018f*s), .301f*s,.217f*s,
                    Hex("88BECE"), Hex("AED1D5"), 1, .55f);
                m.Ring(P(0,y+.002f*s,0), .368f*s,.278f*s,.013f*s,Cream,24,9,9);
            }
            else
            {
                WaterDisc(m, P(0,y,0), .397f*s,.31f*s, WaterDeep, Water, 1, 1);
                m.Ring(P(0,y+.001f*s,0), .379f*s,.295f*s,.008f*s,Rim,24,12,8);
            }
            for(int i=0;i<7;i++)
            {
                float a = (.3f+i*.88f);
                if(!frozen && (i==0 || i==3)) continue;
                float x = .40f*Mathf.Cos(a)*s, z = .329f*Mathf.Sin(a)*s;
                Stone(m,x,.105f*s,z,V(.075f,.06f,.075f)*s,i+4,frozen ? Ice : Rim);
                if (frozen && i%2==0) Crystal(m, x, z, s*(.15f + (i%3)*.029f));
            }
            if (!frozen)
            {
                m.Tube(P(-.14f*s,.121f*s,.10f*s),P(-.14f*s,.134f*s,.10f*s),.085f*s,.085f*s,Sage,8);
                m.Tube(P(.16f*s,.111f*s,-.12f*s),P(.16f*s,.138f*s,-.12f*s),.055f*s,.054f*s,Mint,7);
                Flower(m,-.14f*s,.10f*s,.17f*s,s*.62f,Pink);
                m.Tube(P(.32f*s,.04f*s,-.16f*s), P(.36f*s,.27f*s,-.22f*s),.011f*s,.008f*s,Fern,5);
                m.Tube(P(.36f*s,.25f*s,-.22f*s), P(.375f*s,.32f*s,-.23f*s),.019f*s,.012f*s,Wood,6);
            }
        }

        private static void WaterDisc(FacetMesh m, Vector3 center, float rx, float rz,
            Color deep, Color shallow, int kind, float intensity)
        {
            // The shaded shallows are part of the opaque mesh. Surface animation uses no extra renderer.
            void Draw()
            {
                const int sides = 24;
                for (int i = 0; i < sides; i++)
                {
                    float a = i * Mathf.PI * 2 / sides;
                    float b = (i + 1) * Mathf.PI * 2 / sides;
                    Vector3 Edge(float angle, float radius) =>
                        center + P(Mathf.Cos(angle)*rx*radius, 0, Mathf.Sin(angle)*rz*radius);
                    Vector3 innerA = Edge(a,.72f), innerB = Edge(b,.72f);
                    m.Out(center, innerA, innerB, Vector3.up, deep);
                    m.Quad(innerA, Edge(a,1), Edge(b,1), innerB, Vector3.up,
                        Color.Lerp(deep, shallow, .62f + .20f * Mathf.Sin(i*.66f)));
                }
            }
            if (kind == 0) Draw();
            else m.OnSurface(p => new Vector4((p.x-center.x)/rx,(p.z-center.z)/rz,kind,intensity), Draw);
        }

        private void Cabin(FacetMesh m, float s, bool snow)
        {
            m.Box(P(0,.046f*s,0), V(.73f,.083f,.64f)*s, Ore);
            m.Box(P(0,.282f*s,0), V(.64f,.43f,.53f)*s, Tan);
            for (int i=0; i<5; i++)
            {
                float y = (.13f+i*.066f)*s;
                m.Box(P(0,y,-.267f*s),V(.65f,.014f,.016f)*s,Brown);
                m.Box(P(.322f*s,y,0),V(.016f,.014f,.54f)*s,Brown);
            }
            Roof(m,s,.51f*s,.035f*s,.40f*s,.355f*s,.22f*s,snow ? Snow : Deep);
            Roof(m,s,.49f*s,.035f*s,.418f*s,.37f*s,.22f*s,Bark);
            // A few standing seams articulate the roof at island zoom without adding a material.
            for (int i=0;i<4;i++)
            {
                float z = (-.245f+i*.167f)*s;
                Color seam = snow ? Ice : Color.Lerp(Deep,Sage,.42f);
                m.Tube(P(0,.735f*s,z),P(.397f*s,.513f*s,z),.006f*s,.006f*s,seam,4);
                m.Tube(P(0,.735f*s,z),P(-.397f*s,.513f*s,z),.006f*s,.006f*s,seam,4);
            }
            m.Box(P(-.17f*s,.68f*s,.12f*s),V(.104f,.23f,.112f)*s, Wood);
            m.Box(P(-.17f*s,.807f*s,.12f*s),V(.13f,.039f,.137f)*s, Dark);
            m.Box(P(-.13f*s,.197f*s,-.282f*s),V(.161f,.26f,.029f)*s,Bark);
            m.Box(P(-.13f*s,.198f*s,-.302f*s),V(.131f,.239f,.021f)*s,Deep);
            m.Orb(P(-.084f*s,.193f*s,-.316f*s),V(.010f,.010f,.009f)*s,Gold,5,3);
            Window(m,.138f*s,.304f*s,-.285f*s,s);
            m.At(P(.324f*s,0,.025f*s),-90,() => Window(m,0,.31f*s,-.007f*s,s));
            m.Box(P(-.13f*s,.042f*s,-.347f*s),V(.25f,.056f,.117f)*s,Ore);
        }

        private void Roof(FacetMesh m, float s, float eave, float offset, float halfX, float halfZ, float rise, Color color)
        {
            var fl = P(-halfX,eave,offset-halfZ); var fr = P(halfX,eave,offset-halfZ);
            var bl = P(-halfX,eave,offset+halfZ); var br = P(halfX,eave,offset+halfZ);
            var ridge = P(0,eave+rise,offset-halfZ); var farRidge = P(0,eave+rise,offset+halfZ);
            m.Quad(fl,bl,farRidge,ridge,Vector3.up,color);
            m.Quad(fr,ridge,farRidge,br,Vector3.up,color);
            m.Out(fl,fr,ridge,Vector3.back,Tan); m.Out(bl,br,farRidge,Vector3.forward,Tan);
            m.Tube(ridge,farRidge,.018f*s,.018f*s,s>.8f ? Color.Lerp(color,Cream,.2f) : color,5);
        }

        private void Window(FacetMesh m, float x, float y, float z, float s)
        {
            m.Box(P(x,y,z),V(.152f,.146f,.022f)*s,Bark);
            m.Box(P(x,y,z-.018f*s),V(.116f,.113f,.02f)*s,Gold);
            m.Box(P(x,y,z-.032f*s),V(.014f,.113f,.013f)*s,Tan);
            m.Box(P(x,y,z-.033f*s),V(.116f,.015f,.012f)*s,Tan);
            m.Box(P(x,y-.073f*s,z-.030f*s),V(.181f,.022f,.043f)*s,Wood);
        }

        private void Birdhouse(FacetMesh m)
        {
            m.Orb(P(0,.036f,0),V(.22f,.039f,.22f),Moss,9,3);
            m.Box(P(0,.37f,0),V(.087f,.73f,.092f),Wood);
            m.Tube(P(0,.004f,0),P(0,.093f,0),.126f,.101f,Ore,7);
            m.Box(P(0,.747f,0),V(.355f,.044f,.31f),Bark);
            m.Tube(P(0,.54f,-.046f),P(0,.723f,-.117f),.025f,.020f,Bark,5);
            m.Tube(P(0,.54f,.046f),P(0,.723f,.117f),.025f,.020f,Bark,5);
            m.Box(P(0,.91f,0),V(.292f,.32f,.261f),Tan);
            Roof(m, .8f,1.06f,.008f,.20f,.176f,.14f, Rose);
            m.Tube(P(0,.921f,-.132f),P(0,.921f,-.145f),.063f,.061f,Dark,12);
            m.Tube(P(0,.805f,-.14f),P(0,.805f,-.265f),.019f,.018f,Wood,7);
        }

        private void Lantern(FacetMesh m, float s, bool frozen)
        {
            m.Tube(P(0,.004f,0),P(0,.078f*s,0),.24f*s,.19f*s,Ore,8);
            m.Tube(P(0,.067f*s,0),P(0,.51f*s,0),.069f*s,.051f*s,Wood,7);
            m.Box(P(0,.47f*s,0),V(.31f,.053f,.29f)*s,Bark);
            m.Box(P(0,.62f*s,0),V(.19f,.25f,.18f)*s,Gold);
            m.Box(P(0,.635f*s,-.093f*s),V(.106f,.116f,.01f)*s,Cream);
            foreach(float x in new[] {-.117f,.117f})
                foreach(float z in new[] {-.104f,.104f})
                    m.Box(P(x*s,.62f*s,z*s),V(.033f,.27f,.032f)*s,Bark);
            m.Tube(P(0,.75f*s,0),P(0,.91f*s,0),.245f*s,.031f*s,frozen ? Snow : Deep,4);
            m.Orb(P(0,.923f*s,0),V(.055f,.056f,.055f)*s,Wood,7,3);
        }

        private void Bench(FacetMesh m, float s)
        {
            foreach(float x in new[] {-.26f,.26f})
            {
                m.Box(P(x*s,.091f*s,-.10f*s),V(.07f,.18f,.069f)*s,Ore);
                m.Box(P(x*s,.16f*s,.106f*s),V(.07f,.32f,.07f)*s,Ore);
                m.Box(P(x*s,.249f*s,-.008f*s),V(.07f,.048f,.25f)*s,Wood);
            }
            for(int i=0;i<4;i++) m.Box(P(0,.179f*s,(-.13f+i*.068f)*s),V(.72f,.055f,.056f)*s,Tan);
            for(int i=0;i<2;i++) m.Box(P(0,(.271f+i*.074f)*s,.104f*s),V(.70f,.059f,.051f)*s,Tan);
        }

        private void Crystal(FacetMesh m, float x, float z, float h)
        {
            m.At(P(x,.072f,z),31,() =>
            {
                m.Tube(Vector3.zero,P(.016f,h*.73f,0),h*.31f,h*.26f,Blue,5);
                m.Tube(P(.016f,h*.73f,0),P(.034f,h,.012f),h*.26f,0,Ice,5);
            });
        }

        private void Falls(FacetMesh m)
        {
            // Build a stepped, grounded cliff around a channel, leaving the headwater visible from above.
            m.At(P(0,0,-.31f),0,()=>Pond(m,1.38f,false));
            for (int side=-1; side<=1; side+=2)
            {
                float x = side*.46f;
                Stone(m,x,.275f,.14f,V(.36f,.28f,.47f),34+side,Dark);
                Stone(m,side*.62f,.51f,.38f,V(.26f,.38f,.42f),38+side,Ore);
                Stone(m,side*.45f,.76f,.40f,V(.26f,.30f,.42f),42+side,Ore);
                Stone(m,side*.48f,.99f,.41f,V(.21f,.093f,.40f),48+side,Moss);
                Stone(m,side*.54f,.295f,-.22f,V(.23f,.31f,.25f),64+side,Rim);
                Stone(m,side*.53f,.50f,-.06f,V(.22f,.13f,.21f),70+side,Moss);
            }
            Stone(m,0,.47f,.38f,V(.43f,.51f,.48f),71,Dark);
            Stone(m,.046f,.95f,.745f,V(.40f,.14f,.18f),72,Ore);
            Stone(m,-.32f,1.03f,.63f,V(.18f,.075f,.23f),78,Moss);

            var rows = new (float z, float y, float width, float shift)[]
            {
                (.78f,.998f,.25f,.016f), (.64f,1.032f,.35f,-.028f), (.45f,1.033f,.31f,-.016f),
                (.28f,1.023f,.26f,.030f), (.09f,1.016f,.29f,.018f), (-.04f,.984f,.31f,0),
                (-.15f,.894f,.34f,-.010f), (-.22f,.72f,.37f,-.005f), (-.275f,.53f,.385f,.013f),
                (-.33f,.33f,.40f,.018f), (-.42f,.155f,.42f,.013f)
            };
            const int columns = 7;
            for (int row = 0; row < rows.Length-1; row++)
            {
                Vector3 Point(int ri, int column)
                {
                    var sample = rows[ri];
                    float across = 2f * column / columns - 1;
                    float facet = .017f * Mathf.Sin(column * 2.3f + ri * .68f);
                    return P(sample.shift + sample.width * across, sample.y + facet * (1-across*across), sample.z);
                }
                for (int column = 0; column < columns; column++)
                {
                    Vector3 a=Point(row,column), b=Point(row,column+1),
                        c=Point(row+1,column+1), d=Point(row+1,column);
                    float v0=1-(rows[row].z+.42f)/1.2f, v1=1-(rows[row+1].z+.42f)/1.2f;
                    m.OnSurface(p =>
                    {
                        float t=Mathf.InverseLerp(a.z,d.z,p.z);
                        float u=Mathf.InverseLerp(Mathf.Lerp(a.x,d.x,t),Mathf.Lerp(b.x,c.x,t),p.x);
                        return new Vector4((column+u)/columns,Mathf.Lerp(v0,v1,t),2,1);
                    }, () => m.Quad(a,b,c,d,Vector3.up+Vector3.back,
                        Color.Lerp(row<5 ? WaterDeep : Hex("68AEB5"), Ice,
                            .15f + .19f*Mathf.Sin(column*2.8f+row*.38f) + (column==0 || column==columns-1 ? .14f : 0))));
                }
            }

            WaterDisc(m,P(.01f,.158f,-.438f),.37f,.13f,Hex("B6DDD5"),Water,3,1);
            for (int i=0;i<6;i++)
            {
                float x=-.30f+i*.116f;
                m.Orb(P(x,.162f,-.465f-(i%2)*.031f),V(.053f,.014f,.023f),Hex("CEE9DD"),7,3);
            }
            m.At(P(.66f,.005f,-.42f),20,()=>Flowers(m,.56f));
            m.At(P(-.61f,1.015f,.45f),25,()=>Fir(m,.53f,false,false));
        }

        private void Sanctuary(FacetMesh m)
        {
            m.Orb(P(0,.055f,0),V(.83f,.064f,.80f),Moss,15,4);
            m.At(P(-.37f,0,.20f),7,()=>Broadleaf(m,.77f));
            m.At(P(.37f,0,-.27f),12,()=>Pond(m,.98f,false));
            m.At(P(-.45f,0,-.40f),8,()=>Flowers(m,.74f));
            m.At(P(.49f,0,.44f),-22,()=>Flowers(m,.72f));
            m.At(P(.44f,0,.53f),18,()=>Bench(m,.69f));
            for(int i=0;i<5;i++) Stone(m,-.27f+i*.115f,.074f,-.71f+i*.065f,V(.075f,.032f,.064f),i+13,Tan);
        }

        private void WorldTree(FacetMesh m)
        {
            m.Orb(P(0,.078f,0),V(.82f,.095f,.78f),Moss,16,4);
            for(int i=0;i<7;i++)
            {
                float a = i * 6.283185f / 7;
                var p = P(Mathf.Cos(a),0,Mathf.Sin(a));
                m.Tube(P(0,.38f,0), p*.39f+Vector3.up*.103f,.13f,.087f,Bark,6);
                m.Tube(p*.39f+Vector3.up*.103f,p*.76f+Vector3.up*.043f,.087f,.017f,Wood,6);
                var b = p*.53f+Vector3.up*(1.39f+.22f*(i%2));
                m.Tube(P(0,.88f+i*.043f,0),b,.075f,.030f,Wood,6);
                m.Orb(b+Vector3.up*.18f,V(.36f,.35f,.35f),i%3==0?Mint:i%3==1?Sage:Deep,8,4,new System.Random(9+i));
                m.Orb(b+Vector3.down*.17f,V(.029f,.052f,.032f),Gold,6,3);
            }
            m.Tube(P(0,.04f,0),P(-.09f,1.87f,.07f),.197f,.086f,Bark,9);
            m.Orb(P(0,2.01f,.03f),V(.57f,.49f,.55f),Moss,10,5,new System.Random(104));
            m.Orb(P(-.20f,2.27f,.08f),V(.35f,.33f,.37f),Mint,8,4);
            Stone(m,-.41f,.10f,-.44f,V(.16f,.12f,.17f),6,Ore);
            m.At(P(.49f,.09f,-.31f),10,()=>Flowers(m,.69f));
        }

        private void Wonderland(FacetMesh m)
        {
            m.Orb(P(0,.057f,0),V(.89f,.067f,.862f),Snow,16,4);
            m.At(P(-.39f,.050f,.32f),-12,()=>Cabin(m,.94f,true));
            m.At(P(.52f,.06f,.48f),0,()=>Fir(m,.97f,true,false));
            m.At(P(.55f,.02f,-.45f),0,()=>Fir(m,.71f,true,false));
            m.At(P(-.02f,.04f,-.40f),8,()=>Pond(m,1.06f,true));
            m.At(P(-.66f,.05f,-.44f),12,()=>Lantern(m,.71f,true));
            m.At(P(.18f,.06f,.43f),0,()=>Lantern(m,.52f,true));
            for(int i=0;i<4;i++) Stone(m,-.42f+i*.108f,.08f,-.68f+i*.065f,V(.065f,.041f,.052f),i+40,Ice);
        }
    }
}
