using System;
using UnityEngine;
using UnityEngine.UI;

namespace ReWorld.UI
{
    /// <summary>Shared UGUI layout and colors drawn from the existing diorama palette.</summary>
    internal static class UiKit
    {
        internal static readonly Color Paper=ColorOf("F3F5EF"), Card=ColorOf("FEFFFB"),
            Ink=ColorOf("1D3027"), Muted=ColorOf("506456"), Green=ColorOf("275A43"),
            Soft=ColorOf("E7EFE7"), Line=ColorOf("D6E2D6"), Accent=ColorOf("A67954"),
            White=ColorOf("FFFFFF"), Warning=ColorOf("884630"), WarnSurface=ColorOf("F6EAE2"),
            Illustration=ColorOf("F4F1E7"), MapFog=ColorOf("DDE7DB"), MapExplored=ColorOf("A6C6A6"),
            MapCurrent=ColorOf("275A43");
        private static Font regularFont, strongFont, fallbackFont;
        private static Sprite cornerMask;

        // One shared nine-slice preserves the same corner radius on cards, controls, and chips.
        private static Sprite Corners()
        {
            if(cornerMask!=null)return cornerMask;
            const int size=64, radius=15, edge=17;
            var texture=new Texture2D(size,size,TextureFormat.RGBA32,false) {name="ReWorld rounded corners",wrapMode=TextureWrapMode.Clamp};
            var pixels=new Color32[size*size];
            for(int y=0;y<size;y++)
                for(int x=0;x<size;x++)
                {
                    float dx=Mathf.Max(0,Mathf.Abs(x+.5f-size/2f)-(size/2f-radius));
                    float dy=Mathf.Max(0,Mathf.Abs(y+.5f-size/2f)-(size/2f-radius));
                    byte alpha=(byte)Mathf.RoundToInt(255*Mathf.Clamp01(radius+.5f-Mathf.Sqrt(dx*dx+dy*dy)));
                    pixels[y*size+x]=new Color32(255,255,255,alpha);
                }
            texture.SetPixels32(pixels);texture.Apply(false,true);
            cornerMask=UnityEngine.Sprite.Create(texture,new Rect(0,0,size,size),new Vector2(.5f,.5f),100,0,
                SpriteMeshType.FullRect,new Vector4(edge,edge,edge,edge));
            return cornerMask;
        }

        private static Color ColorOf(string hex)
        {
            ColorUtility.TryParseHtmlString("#"+hex,out var color);
            return color;
        }

        internal static RectTransform Rect(Transform parent,string name)
        {
            var rt=new GameObject(name,typeof(RectTransform)).GetComponent<RectTransform>();
            rt.SetParent(parent,false);
            rt.localScale=Vector3.one;
            return rt;
        }

        internal static void Anchor(RectTransform rt,Vector2 min,Vector2 max,Vector2 low,Vector2 high)
        {
            rt.anchorMin=min;rt.anchorMax=max;rt.offsetMin=low;rt.offsetMax=high;
        }

        internal static void Fill(RectTransform rt) => Anchor(rt,Vector2.zero,Vector2.one,Vector2.zero,Vector2.zero);

        internal static Image Surface(RectTransform rt,Color color,bool input=true,bool rounded=false)
        {
            var image=rt.gameObject.AddComponent<Image>();
            image.color=color;image.raycastTarget=input;
            if(rounded){image.sprite=Corners();image.type=Image.Type.Sliced;}
            return image;
        }

        internal static LayoutElement Element(RectTransform item,float height=-1,float width=-1,float vertical=-1,float horizontal=-1)
        {
            var size=item.GetComponent<LayoutElement>();
            if(size==null)size=item.gameObject.AddComponent<LayoutElement>();
            size.minHeight=height;size.preferredHeight=height;size.minWidth=width;size.preferredWidth=width;
            // A fixed header or tab row must not inherit its layout group's stretch weight.
            size.flexibleHeight=vertical>=0 ? vertical : height>=0 ? 0 : -1;
            size.flexibleWidth=horizontal>=0 ? horizontal : width>=0 ? 0 : -1;
            return size;
        }

        internal static RectTransform Stack(Transform parent,string name,int gap=10,int padding=0,Color? surface=null)
        {
            var rt=Rect(parent,name);
            if(surface.HasValue)Surface(rt,surface.Value,true,surface.Value!=Paper);
            Configure(rt.gameObject.AddComponent<VerticalLayoutGroup>(),gap,padding,false);
            return rt;
        }

        internal static RectTransform Row(Transform parent,string name,int gap=9,int padding=0,Color? surface=null)
        {
            var rt=Rect(parent,name);
            if(surface.HasValue)Surface(rt,surface.Value,true,surface.Value!=Paper);
            Configure(rt.gameObject.AddComponent<HorizontalLayoutGroup>(),gap,padding,true);
            return rt;
        }

        private static void Configure(HorizontalOrVerticalLayoutGroup group,int gap,int padding,bool row)
        {
            group.spacing=gap;group.padding=new RectOffset(padding,padding,padding,padding);
            group.childControlWidth=true;group.childControlHeight=true;
            group.childForceExpandWidth=!row;group.childForceExpandHeight=row;
            group.childAlignment=row?TextAnchor.MiddleLeft:TextAnchor.UpperLeft;
        }

        internal static Text Label(Transform parent,string value,int size=14,Color? color=null,bool strong=false,
            TextAnchor align=TextAnchor.MiddleLeft)
        {
            var rt=Rect(parent,"Text");
            var text=rt.gameObject.AddComponent<Text>();
            if(fallbackFont==null)
            {
                fallbackFont=Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                regularFont=Resources.Load<Font>("ReWorldUI/Inter-Regular");
                strongFont=Resources.Load<Font>("ReWorldUI/Inter-Semibold");
            }
            var face=strong?strongFont:regularFont;
            text.font=face!=null?face:fallbackFont;
            text.fontSize=size;text.fontStyle=face==null&&strong?FontStyle.Bold:FontStyle.Normal;text.alignment=align;
            text.supportRichText=false;text.color=color??Ink;text.text=value??"";text.raycastTarget=false;
            text.horizontalOverflow=HorizontalWrapMode.Wrap;text.verticalOverflow=VerticalWrapMode.Overflow;
            return text;
        }

        internal static Button Button(Transform parent,string caption,Action click,bool primary=false,int height=43,int minWidth=-1)
        {
            var rt=Rect(parent,caption);
            Element(rt,height,minWidth,-1,1);
            var button=Control(rt,primary?Green:Soft,click);
            var textColor=primary?White:Green;
            var text=Label(rt,caption,14,textColor,true,TextAnchor.MiddleCenter);
            Anchor(text.rectTransform,Vector2.zero,Vector2.one,new Vector2(7,2),new Vector2(-7,-2));
            text.resizeTextForBestFit=true;text.resizeTextMinSize=11;text.resizeTextMaxSize=14;
            return button;
        }

        private static Button Control(RectTransform rt,Color color,Action click)
        {
            var image=Surface(rt,color,true,true);
            var button=rt.gameObject.AddComponent<Button>();
            button.targetGraphic=image;
            var tint=button.colors;
            tint.highlightedColor=new Color(.95f,.97f,.95f);tint.pressedColor=new Color(.82f,.88f,.83f);
            tint.disabledColor=new Color(.72f,.76f,.72f);tint.fadeDuration=.10f;button.colors=tint;
            var keys=button.navigation;keys.mode=Navigation.Mode.None;button.navigation=keys;
            if(click!=null)button.onClick.AddListener(()=>click());
            else button.interactable=false;
            return button;
        }

        internal static void Tab(Transform parent,string name,int icon,bool selected,Action click)
        {
            var rect=Stack(parent,name,1,4);
            Element(rect,48,-1,-1,1);
            var group=rect.GetComponent<VerticalLayoutGroup>();
            group.childAlignment=TextAnchor.MiddleCenter;group.childForceExpandWidth=false;
            Control(rect,selected?Soft:Card,click);
            var iconRect=Rect(rect,"Tab icon");Element(iconRect,18,20);
            var mark=iconRect.gameObject.AddComponent<NavigationGlyph>();
            mark.SetShape(icon);mark.color=selected?Green:Muted;mark.raycastTarget=false;
            Label(rect,name,11,selected?Green:Muted,selected,TextAnchor.MiddleCenter);
        }

        internal static ScrollRect Scroll(Transform parent,out RectTransform content,int padding=17,int gap=13)
        {
            var outer=Rect(parent,"Scroll");
            Element(outer,-1,-1,1,1);
            var scroll=outer.gameObject.AddComponent<ScrollRect>();
            scroll.horizontal=false;scroll.movementType=ScrollRect.MovementType.Clamped;scroll.scrollSensitivity=25;
            var viewport=Rect(outer,"Viewport");
            Fill(viewport);
            // Transparent viewport receives drag events without covering the world behind it.
            Surface(viewport,Color.clear);viewport.gameObject.AddComponent<RectMask2D>();
            content=Stack(viewport,"Sections",gap,padding);
            content.anchorMin=new Vector2(0,1);content.anchorMax=Vector2.one;
            content.pivot=new Vector2(.5f,1);content.offsetMin=Vector2.zero;content.offsetMax=Vector2.zero;
            content.gameObject.AddComponent<ContentSizeFitter>().verticalFit=ContentSizeFitter.FitMode.PreferredSize;
            scroll.viewport=viewport;scroll.content=content;
            return scroll;
        }

        internal static Image Sprite(Transform parent,Sprite sprite,float height,float width=-1)
        {
            var rt=Rect(parent,"Artwork");Element(rt,height,width);
            var view=Surface(rt,White,false);
            view.sprite=sprite;view.preserveAspect=true;
            return view;
        }
    }
}
