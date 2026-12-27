using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using Edge = ZeroEngine.ModSystem.UI.ContentPanelGraphic.Shape;

namespace ZeroEngine.ModSystem.UI
{
    /// <summary>A text-first content browser. The host supplies fonts, labels, images and executable commands.</summary>
    public sealed class ContentMenuView : IDisposable
    {
        private sealed class Row
        {
            internal Button Button;
            internal Image Edge;
            internal Graphic Wash;
            internal TMP_Text Title, State;
        }

        private readonly ContentMenuTheme palette;
        private readonly List<Row> rows = new();
        private readonly List<Action> unlink = new();
        private readonly ContentMenuModel model = new();
        private readonly RectTransform frame, list, banner, content, track, body, fieldArea;
        private readonly ScrollRect scroll;
        private readonly Button dlcTab, modsTab, primary, refresh, close, browse, copy;
        private readonly Image dlcMark, modsMark, progress;
        private readonly TMP_Text heading, notice, empty, section, detailTitle, detailMeta, description, status;
        private readonly TMP_Text[] keys = new TMP_Text[4], values = new TMP_Text[4];
        private readonly RawImage art, portrait;
        private readonly ContentMenuMotion motion;
        private readonly Action<ContentCommand, string> dispatch;
        private const float Pitch = 79f, ViewHeight = 406f, ListWidth = 368f;
        private bool disposed;

        public ContentMenuModel Model => model;
        public Button DlcTab => dlcTab;
        public Button ModsTab => modsTab;
        public Button Primary => primary;
        public Button Close => close;
        public Button RefreshButton => refresh;
        public RectTransform Viewport => scroll.viewport;
        public Button RowButton(int index) => index >= 0 && index < model.Rows.Count ? rows[index].Button : null;

        public ContentMenuView(RectTransform parent, ContentMenuTheme theme, Action<ContentCommand,string> command,
            Button refreshButton = null, Button closeButton = null, Button browseButton = null, Button copyButton = null)
        {
            if (!parent) throw new ArgumentNullException(nameof(parent));
            palette = theme ?? new ContentMenuTheme();
            dispatch = command ?? throw new ArgumentNullException(nameof(command));
            frame = Rect(parent,"Content menu",0,0,1280,636);
            frame.anchorMin = frame.anchorMax = frame.pivot = new Vector2(.5f,.5f);
            if (!palette.Embedded) frame.gameObject.AddComponent<Image>().color = palette.Background;
            motion = frame.gameObject.AddComponent<ContentMenuMotion>();
            motion.Bind(frame,palette.Embedded);

            Block(frame,"Title mark",14,12,3,29,palette.Accent);
            heading = Label(frame,"Title",30,0,526,55,30,palette.Text,true);
            notice = Label(frame,"Notice",565,0,526,55,18,palette.Muted);
            notice.alignment = TextAlignmentOptions.MidlineRight;
            Block(frame,"Header line",13,59,1254,1,Alpha(palette.Muted,.38f));
            Rule(frame,13,59,322,Alpha(palette.Accent,.85f));
            close = Control(frame,closeButton,"Close",1122,3,145,44,21,ContentCommand.Close);
            Block(frame,"Column line",407,78,1,540,Alpha(palette.Muted,.29f));

            dlcTab = ButtonAt(frame,"DLC",14,71,179,54,25);
            modsTab = ButtonAt(frame,"Mods",205,71,178,54,25);
            Block(frame,"Tab line",14,126,370,1,Alpha(palette.Muted,.26f));
            dlcMark = Block(frame,"Current DLC",14,125,179,2,palette.Accent);
            modsMark = Block(frame,"Current mods",205,125,178,2,palette.Accent);
            Listen(dlcTab,()=>ShowPage(ContentPage.Dlc));
            Listen(modsTab,()=>ShowPage(ContentPage.Mods));

            list = Rect(frame,"List",14,143,382,ViewHeight);
            list.gameObject.AddComponent<Image>().color = Color.clear;
            var viewport = Rect(list,"Viewport",0,0,ListWidth,ViewHeight);
            viewport.gameObject.AddComponent<RectMask2D>();
            content = Rect(viewport,"Rows",0,0,ListWidth,ViewHeight);
            scroll = list.gameObject.AddComponent<ScrollRect>();
            scroll.viewport = viewport;
            scroll.content = content;
            scroll.horizontal = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 38;
            track = Rect(list,"Track",374,0,3,ViewHeight);
            Block(track,"Track background",0,0,3,ViewHeight,Alpha(palette.Muted,.2f));
            progress = Block(track,"Position",0,0,3,60,Alpha(palette.Text,.52f));
            scroll.onValueChanged.AddListener(_=>UpdateScroll());
            empty = Label(frame,"Empty",435,136,815,338,25,palette.Muted);
            empty.alignment = TextAlignmentOptions.Center;

            body = Rect(frame,"Details",426,78,840,536);
            banner = Rect(body,"Illustration",0,0,840,378);
            banner.gameObject.AddComponent<RectMask2D>();
            art = Raw(banner,"Scene",0,0,840,378);
            portrait = Raw(banner,"Portrait",264,0,646,576);
            Draw(banner,Edge.Left,0,0,680,378,Alpha(palette.Background,1f));
            Draw(banner,Edge.Left,0,0,437,378,Alpha(palette.Background,.82f));
            Draw(banner,Edge.Bottom,0,182,840,196,Alpha(palette.Background,1f));
            Draw(banner,Edge.Top,0,0,840,38,Alpha(palette.Background,.35f));

            detailTitle = Label(body,"Name",17,13,788,68,41,palette.Text,true);
            detailMeta = Label(body,"Subtitle",19,90,780,70,21,palette.Muted);
            detailMeta.textWrappingMode = TextWrappingModes.Normal;
            detailMeta.alignment = TextAlignmentOptions.TopLeft;
            section = Label(body,"Section",18,347,792,37,20,palette.Muted);
            description = Label(body,"Description",17,386,804,79,25,palette.Text);
            description.alignment = TextAlignmentOptions.TopLeft;
            description.textWrappingMode = TextWrappingModes.Normal;
            description.lineSpacing = 5;
            description.fontSizeMin = 17;
            fieldArea = Rect(body,"Properties",16,139,806,188);
            for (int i=0; i<keys.Length; i++)
            {
                float y = i * 46f;
                keys[i] = Label(fieldArea,"Field",0,y,192,45,20,palette.Muted);
                values[i] = Label(fieldArea,"Value",196,y,609,45,21,palette.Text);
                Rule(keys[i].transform,0,45,790,Alpha(palette.Muted,.32f));
            }
            Block(body,"Action line",17,466,807,1,Alpha(palette.Muted,.32f));
            status = Label(body,"Status",18,481,810,54,21,palette.Text);
            primary = ButtonAt(body,"Primary",548,481,275,54,23);
            Wash(primary.transform,275,54,Alpha(palette.Accent,.42f)).transform.SetAsFirstSibling();
            Block(primary.transform,"Focus bar",0,10,3,34,palette.Accent);
            Rule(primary.transform,0,0,275,Alpha(palette.Accent,.62f));
            Rule(primary.transform,0,53,275,Alpha(palette.Accent,.62f));
            Listen(primary,()=>
            {
                ContentItem item = model.Selected;
                if (item != null && item.ActionEnabled) dispatch(item.Action,item.Id);
            });

            Rule(frame,14,564,370,Alpha(palette.Muted,.50f));
            refresh = Control(frame,refreshButton,"Refresh",14,572,171,48,20,ContentCommand.Refresh);
            browse = Control(frame,browseButton,"Browse",185,572,203,48,19,ContentCommand.BrowseMods);
            copy = Control(body,copyButton,"Copy",347,481,184,54,19,ContentCommand.CopyErrors);
        }

        private static Color Alpha(Color value,float alpha) { value.a=alpha; return value; }

        private static void Place(RectTransform rect,float x,float y,float width,float height)
        {
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0,1);
            rect.anchoredPosition = new Vector2(x,-y);
            rect.sizeDelta = new Vector2(width,height);
            rect.localScale = Vector3.one;
        }

        private static RectTransform Rect(Transform parent,string name,float x,float y,float w,float h)
        {
            var rt = (RectTransform)new GameObject(name,typeof(RectTransform)).transform;
            rt.gameObject.layer = parent.gameObject.layer;
            rt.SetParent(parent,false);
            Place(rt,x,y,w,h);
            return rt;
        }

        private static Image Block(Transform parent,string name,float x,float y,float w,float h,Color c)
        {
            var img = Rect(parent,name,x,y,w,h).gameObject.AddComponent<Image>();
            img.color = c;
            img.raycastTarget = false;
            return img;
        }

        private static ContentPanelGraphic Draw(Transform parent,Edge shape,float x,float y,float w,float h,Color c)
        {
            var g = Rect(parent,shape.ToString(),x,y,w,h).gameObject.AddComponent<ContentPanelGraphic>();
            g.Paint(shape,c);
            return g;
        }

        private static RawImage Raw(Transform parent,string name,float x,float y,float w,float h)
        {
            var img = Rect(parent,name,x,y,w,h).gameObject.AddComponent<RawImage>();
            img.raycastTarget = false;
            return img;
        }

        private Graphic Rule(Transform parent,float x,float y,float width,Color color)
        {
            if (!palette.Hairline) return Draw(parent,Edge.Left,x,y,width,1,color);
            var rule=Raw(parent,"Rule",x,y,width,1);
            rule.texture=palette.Hairline;
            rule.color=color;
            return rule;
        }

        private Graphic Wash(Transform parent,float w,float h,Color color)
        {
            if (!palette.SelectionWash) return Draw(parent,Edge.Left,0,0,w,h,color);
            var wash=Raw(parent,"Wash",0,0,w,h);
            wash.texture=palette.SelectionWash;
            wash.color=color;
            return wash;
        }

        private TMP_Text Label(Transform parent,string name,float x,float y,float w,float h,float size,Color color,bool bold=false)
        {
            var t=Rect(parent,name,x,y,w,h).gameObject.AddComponent<TextMeshProUGUI>();
            Style(t,size,color,bold);
            return t;
        }

        private void Style(TMP_Text t,float size,Color color,bool bold)
        {
            if (palette.Font) t.font=palette.Font;
            t.richText=false;
            t.parseCtrlCharacters=false;
            t.raycastTarget=false;
            t.alignment=TextAlignmentOptions.MidlineLeft;
            t.fontStyle=bold?FontStyles.Bold:FontStyles.Normal;
            t.enableAutoSizing=true;
            t.fontSize=t.fontSizeMax=size*Mathf.Clamp(palette.TextScale,.8f,1.35f);
            t.fontSizeMin=Mathf.Max(15f,size*.66f);
            t.textWrappingMode=TextWrappingModes.NoWrap;
            t.overflowMode=TextOverflowModes.Ellipsis;
            t.color=color;
        }

        private void ButtonStyle(Button button,float focusAlpha=.22f)
        {
            var image=button.GetComponent<Image>();
            if (!image) image=button.gameObject.AddComponent<Image>();
            image.sprite=null; image.type=Image.Type.Simple; image.raycastTarget=true; image.color=Color.white;
            button.targetGraphic=image;
            button.transition=Selectable.Transition.ColorTint;
            var colors=ColorBlock.defaultColorBlock;
            colors.normalColor=colors.disabledColor=Color.clear;
            colors.selectedColor=colors.highlightedColor=Alpha(palette.Accent,focusAlpha);
            colors.pressedColor=Alpha(palette.Accent,.41f);
            colors.fadeDuration=.10f;
            button.colors=colors;
        }

        private static TMP_Text LabelOf(Button button) => button.GetComponentInChildren<TMP_Text>(true);

        private Button ButtonAt(Transform parent,string name,float x,float y,float w,float h,float size,Button existing=null)
        {
            Button button=existing;
            if (button)
            {
                RectTransform rect=(RectTransform)button.transform;
                Transform home=rect.parent;
                int index=rect.GetSiblingIndex();
                unlink.Add(()=>{if (button && home) {rect.SetParent(home,false);rect.SetSiblingIndex(index);}});
                rect.SetParent(parent,false);
                Place(rect,x,y,w,h);
            }
            else button=Rect(parent,name,x,y,w,h).gameObject.AddComponent<Button>();
            var label=LabelOf(button);
            if (!label) label=Label(button.transform,"Label",0,0,w,h,size,palette.Text,true);
            Style(label,size,palette.Text,true);
            Place(label.rectTransform,4,0,w-8,h);
            label.margin=Vector4.zero;
            label.alignment=TextAlignmentOptions.Center;
            ButtonStyle(button);
            return button;
        }

        private Button Control(Transform parent,Button existing,string name,float x,float y,float w,float h,float size,ContentCommand op)
        {
            var b=ButtonAt(parent,name,x,y,w,h,size,existing);
            Listen(b,()=>dispatch(op,null));
            return b;
        }

        private void Listen(Button button,UnityAction action)
        {
            button.onClick.AddListener(action);
            unlink.Add(()=>{if (button) button.onClick.RemoveListener(action);});
        }

        private Row CreateRow(int index)
        {
            var parent=Rect(content,"Item "+(index+1),0,index*Pitch,ListWidth,Pitch-4);
            var button=parent.gameObject.AddComponent<Button>();
            ButtonStyle(button,.04f);
            var row=new Row
            {
                Button=button,
                Wash=Wash(parent,ListWidth,Pitch-4,Alpha(palette.Accent,.4f)),
                Edge=Block(parent,"Selection",0,9,3,Pitch-22,palette.Accent),
                Title=Label(parent,"Name",18,3,335,39,24,palette.Text),
                State=Label(parent,"State",18,41,338,29,18,palette.Muted)
            };
            Rule(parent,16,Pitch-3,ListWidth-20,Alpha(palette.Muted,.24f));
            void Choose()
            {
                if (disposed || !model.Select(index)) return;
                ShowSelection(true);
            }
            button.onClick.AddListener(Choose);
            parent.gameObject.AddComponent<ContentMenuFocus>().Selected=Choose;
            return row;
        }

        private Color Tone(ContentTone tone)
        {
            switch (tone)
            {
                case ContentTone.Ready: return palette.Ready;
                case ContentTone.Pending: return palette.Pending;
                case ContentTone.Error: return palette.Error;
                default: return palette.Muted;
            }
        }

        private static void Crop(RawImage image,Texture source)
        {
            image.gameObject.SetActive(source);
            image.texture=source;
            if (!source) return;
            Rect rect=image.rectTransform.rect;
            float ratio=rect.width*source.height/(rect.height*source.width);
            float w=Mathf.Min(1f,ratio), h=Mathf.Min(1f,1f/ratio);
            image.uvRect=new Rect((1f-w)*.5f,(1f-h)*.5f,w,h);
        }

        private ContentMenuText labels=new ContentMenuText();
        public void Bind(ContentSnapshot data,ContentMenuText strings=null,bool focus=false)
        {
            if (disposed) throw new ObjectDisposedException(nameof(ContentMenuView));
            labels=strings ?? labels;
            model.Refresh(data);
            heading.text=labels.Title;
            LabelOf(refresh).text=labels.Refresh;
            LabelOf(close).text=labels.Close;
            LabelOf(copy).text=labels.Copy;
            LabelOf(browse).text=labels.Browse;
            notice.text=data.Notice;
            notice.gameObject.SetActive(!string.IsNullOrWhiteSpace(data.Notice));
            DrawPage(focus);
            if (focus) motion.Play();
        }

        public void ShowPage(ContentPage page)
        {
            if (disposed || !model.SelectPage(page)) return;
            DrawPage(true);
        }

        private void DrawPage(bool focus)
        {
            bool dlc=model.Page==ContentPage.Dlc;
            var data=model.Snapshot;
            var entries=model.Rows;
            bool any=entries.Count>0;
            void Tab(Button tab, Image mark,string title,bool visible,bool chosen,float x)
            {
                tab.gameObject.SetActive(visible);
                mark.gameObject.SetActive(visible && chosen);
                var label=LabelOf(tab);
                label.text=title;
                label.color=chosen?palette.Text:palette.Muted;
                float width=data.HasDlc && data.HasMods ? 179 : 368;
                Place((RectTransform)tab.transform,x,71,width,54);
                Place(label.rectTransform,4,0,width-8,54);
                Place(mark.rectTransform,x,125,width,2);
            }
            Tab(dlcTab,dlcMark,labels.Dlc,data.HasDlc,dlc,14);
            Tab(modsTab,modsMark,labels.Mods,data.HasMods,!dlc,data.HasDlc ? 205 : 14);
            browse.gameObject.SetActive(!dlc && data.CanBrowse);
            refresh.interactable=close.interactable=true;
            empty.gameObject.SetActive(!any);
            empty.text=dlc?labels.EmptyDlc:labels.EmptyMods;
            list.gameObject.SetActive(any);
            body.gameObject.SetActive(any);
            while (rows.Count<entries.Count) rows.Add(CreateRow(rows.Count));
            for (int i=0;i<rows.Count;i++)
            {
                var r=rows[i];
                r.Button.gameObject.SetActive(i<entries.Count);
                if (i>=entries.Count) continue;
                var item=entries[i];
                r.Title.text=item.Title;
                r.State.text=item.Status;
                r.State.color=Tone(item.Tone);
            }
            float height=Mathf.Max(ViewHeight,entries.Count*Pitch);
            content.sizeDelta=new Vector2(ListWidth,height);
            scroll.StopMovement();
            content.anchoredPosition=Vector2.zero;
            track.gameObject.SetActive(height>ViewHeight);
            ShowSelection(true);
            if (focus) FocusSelected();
        }

        public void FocusSelected()
        {
            var target=RowButton(model.Index);
            if (!target) target=close;
            if (target && target.isActiveAndEnabled) target.Select();
        }

        private void ShowSelection(bool reveal)
        {
            var item=model.Selected;
            bool dlc=model.Page==ContentPage.Dlc;
            bool errors=item!=null && !dlc && model.Snapshot.CanCopy;
            copy.gameObject.SetActive(errors);
            if (item != null)
            {
                for (int i=0;i<model.Rows.Count;i++)
                {
                    var r=rows[i];
                    bool selected=i==model.Index;
                    r.Edge.enabled=r.Wash.enabled=selected;
                    r.Title.color=selected?palette.Text:Color.Lerp(palette.Muted,palette.Text,.6f);
                    r.Title.fontStyle=selected?FontStyles.Bold:FontStyles.Normal;
                }
                bool illustrated=item.Background || item.Portrait;
                banner.gameObject.SetActive(illustrated);
                float textWidth=illustrated?442:798;
                Place(detailTitle.rectTransform,17,illustrated?55:4,textWidth,67);
                Place(detailMeta.rectTransform,19,illustrated?139:77,textWidth,illustrated?106:54);
                detailTitle.text=item.Title;
                detailMeta.text=item.Subtitle;
                section.text=dlc?labels.Contents:labels.Details;
                description.text=item.Detail;
                status.text=string.IsNullOrEmpty(item.Meta)?item.Status:item.Meta;
                status.color=string.IsNullOrEmpty(item.Meta)?Tone(item.Tone):palette.Muted;
                status.rectTransform.sizeDelta=new Vector2(errors?305:item.Action==ContentCommand.None?810:512,54);
                primary.gameObject.SetActive(item.Action!=ContentCommand.None);
                primary.interactable=item.ActionEnabled;
                LabelOf(primary).text=item.ActionLabel;
                LabelOf(primary).color=item.ActionEnabled?palette.Text:palette.Muted;
                fieldArea.gameObject.SetActive(!illustrated && item.Fields.Count>0);
                for (int i=0;i<keys.Length;i++)
                {
                    bool used=i<item.Fields.Count;
                    keys[i].gameObject.SetActive(used);
                    values[i].gameObject.SetActive(used);
                    if (!used) continue;
                    keys[i].text=item.Fields[i].Key;
                    values[i].text=item.Fields[i].Value;
                }
                Crop(art,item.Background);
                if (item.Portrait)
                {
                    float width=586f*item.Portrait.width/item.Portrait.height;
                    Place(portrait.rectTransform,631-width*.5f,0,width,586);
                }
                Crop(portrait,item.Portrait);
                if (reveal)
                {
                    float top=model.Index*Pitch;
                    float y=Mathf.Clamp(content.anchoredPosition.y,top+Pitch-ViewHeight,top);
                    scroll.StopMovement();
                    content.anchoredPosition=new Vector2(0,Mathf.Clamp(y,0,content.sizeDelta.y-ViewHeight));
                    UpdateScroll();
                }
            }
            Navigate();
        }

        private void UpdateScroll()
        {
            if (!track.gameObject.activeSelf || content.sizeDelta.y<=ViewHeight) return;
            float h=ViewHeight*ViewHeight/content.sizeDelta.y;
            Place(progress.rectTransform,0,(ViewHeight-h)*Mathf.Clamp01(content.anchoredPosition.y/(content.sizeDelta.y-ViewHeight)),3,h);
        }

        private static void Link(Button button,Selectable left,Selectable right,Selectable above,Selectable below)
        {
            button.navigation=new Navigation {mode=Navigation.Mode.Explicit,selectOnLeft=left,
                selectOnRight=right,selectOnUp=above,selectOnDown=below};
        }

        private void Navigate()
        {
            var tab=model.Page==ContentPage.Dlc ? dlcTab : modsTab;
            var current=RowButton(model.Index);
            bool action=model.Selected?.ActionEnabled==true;
            bool canCopy=copy.gameObject.activeSelf;
            bool canBrowse=browse.gameObject.activeSelf;
            Button right=action ? primary : canCopy ? copy : close;
            Link(dlcTab,null,model.Snapshot.HasMods?modsTab:close,close,current?current:refresh);
            Link(modsTab,model.Snapshot.HasDlc?dlcTab:null,close,close,current?current:refresh);
            for (int i=0;i<model.Rows.Count;i++)
                Link(rows[i].Button,tab,right,i==0?tab:rows[i-1].Button,
                    i+1<model.Rows.Count?rows[i+1].Button:refresh);
            Button left=canBrowse?browse:refresh;
            Link(refresh,null,canBrowse?browse:canCopy?copy:right,current?current:tab,tab);
            Link(browse,refresh,canCopy?copy:right,current?current:tab,tab);
            Link(copy,left,action?primary:close,current?current:tab,close);
            Link(primary,canCopy?copy:left,close,current?current:tab,close);
            Link(close,action?primary:canCopy?copy:left,null,null,tab);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed=true;
            for (int i=unlink.Count-1;i>=0;i--) unlink[i]();
            unlink.Clear();
            if (!frame) return;
            frame.gameObject.SetActive(false);
            if (Application.isPlaying) UnityEngine.Object.Destroy(frame.gameObject);
            else UnityEngine.Object.DestroyImmediate(frame.gameObject);
        }
    }
}
