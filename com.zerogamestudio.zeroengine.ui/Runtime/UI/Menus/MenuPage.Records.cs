using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.UI.Menus
{
    /// <summary>The caller supplies metadata and image lifetime. Empty and occupied states share one root.</summary>
    public sealed class MenuRecord
    {
        public RectTransform Root { get; internal set; }
        public Button Primary { get; internal set; }
        public Button Remove { get; internal set; }
        public Image Thumbnail { get; internal set; }
        public GameObject Empty { get; internal set; }
        public GameObject Filled { get; internal set; }
        public TextMeshProUGUI Number { get; internal set; }
        public TextMeshProUGUI Name { get; internal set; }
        public TextMeshProUGUI Detail { get; internal set; }
        public TextMeshProUGUI Location { get; internal set; }
        public TextMeshProUGUI Date { get; internal set; }
        public TextMeshProUGUI Duration { get; internal set; }
    }

    public sealed partial class MenuPage
    {
        public ScrollRect RecordList { get; private set; }
        private readonly List<MenuRecord> _records = new();
        private TextMeshProUGUI _counter;
        private Button _back;
        private GameObject _recordSelection;
        private int _recordCount, _previousPage = -1;
        private float _recordHeight;

        private void BuildRecords()
        {
            var l = _style.left;
            var r = l + _style.columnWidth;
            var heading = Text(_body,"Heading",null,true,_style.headingSize);
            Place(heading.rectTransform,l,r-.1f,.813f,.906f);
            _labels.Add("Heading",heading);
            _counter = Text(_body,"Page",null,false,_style.noteSize,TextAlignmentOptions.MidlineRight);
            Place(_counter.rectTransform,r-.14f,r,.813f,.89f);
            Rule(_body,l,r,.8f);
            var scroller = Frame("Records",_body);
            Place(scroller,l-.03f,r+.03f,.209f,.795f);
            RecordList = scroller.gameObject.AddComponent<ScrollRect>();
            RecordList.horizontal = false;
            RecordList.vertical = true;
            RecordList.movementType = ScrollRect.MovementType.Clamped;
            RecordList.scrollSensitivity = _style.row * 1.8f;
            var viewport = Frame("Viewport",scroller);
            viewport.gameObject.AddComponent<RectMask2D>();
            Paint(viewport,Color.clear,true);
            RecordList.viewport = viewport;
            var content = Frame("Content",viewport);
            Place(content,0,1,1,1);
            content.pivot = new Vector2(.5f,1);
            RecordList.content = content;
            Rule(_body,l,r,.205f);
            _back = Action(_body,"BackButton",_spec.backKey,_style.bodySize);
            Place((RectTransform)_back.transform,l-.027f,l+.087f,.124f,.192f);
        }

        /// <summary>Returns an inactive row so the application can wire its data component before Awake.</summary>
        public MenuRecord CreateRecord() => CreateRecord(null);

        /// <summary>Fill a fresh inactive instance of the consumer's row template without a second root.</summary>
        public MenuRecord CreateRecord(RectTransform instance)
        {
            if (!RecordList) throw new InvalidOperationException("This page has no record list.");
            if (instance && (instance.gameObject.activeSelf || instance.parent != RecordList.content || instance.childCount != 0))
                throw new ArgumentException("Expected an inactive, empty row under this list.", nameof(instance));
            var row = new MenuRecord();
            var root = instance ? instance : Frame("Record" + _records.Count, RecordList.content);
            if (instance)
            {
                root.name = "Record" + _records.Count;
                Place(root, 0, 1, 0, 1);
            }
            row.Root = root;
            root.gameObject.SetActive(false);
            var main = Frame("SlotButton",root);
            Place(main,0,.866f,.02f,.98f);
            row.Primary = Widget<Button>(main);
            row.Number = Text(main,"Number",null,false,_style.noteSize,TextAlignmentOptions.Center);
            Place(row.Number.rectTransform,.076f,.24f,.15f,.85f);
            var used = Frame("Used",main);
            row.Filled = used.gameObject;
            var pic = Frame("Thumbnail",used);
            Place(pic,.24f,.457f,.18f,.82f);
            row.Thumbnail = Paint(pic,Color.white);
            row.Thumbnail.preserveAspect = true;
            row.Location = Text(used,"Location",null,true,_style.bodySize);
            Place(row.Location.rectTransform,.48f,.902f,.58f,.88f);
            row.Name = Text(used,"Name",null,false,_style.noteSize);
            Place(row.Name.rectTransform,.48f,.742f,.36f,.59f);
            row.Detail = Text(used,"Detail",null,false,_style.noteSize,TextAlignmentOptions.MidlineRight);
            Place(row.Detail.rectTransform,.745f,.902f,.36f,.59f);
            row.Date = Text(used,"Date",null,false,_style.noteSize-2);
            Place(row.Date.rectTransform,.48f,.76f,.105f,.36f);
            row.Duration = Text(used,"Duration",null,false,_style.noteSize-2,TextAlignmentOptions.MidlineRight);
            Place(row.Duration.rectTransform,.772f,.91f,.105f,.36f);
            var empty = Frame("Empty",main);
            row.Empty = empty.gameObject;
            var emptyText = Text(empty,"EmptyLabel",_spec.emptyKey,true,_style.bodySize);
            Place(emptyText.rectTransform,.273f,.91f,.12f,.88f);
            Target(row.Primary,-1,false,row.Number,row.Name,row.Detail,row.Location,row.Date,row.Duration,emptyText);
            var del = Frame("DeleteButton",root);
            Place(del,.868f,1,.28f,.72f);
            row.Remove = Widget<Button>(del);
            var delText = Text(del,"Remove",_spec.removeKey,false,_style.noteSize,TextAlignmentOptions.Center);
            Place(delText.rectTransform,.125f,.875f,.05f,.95f);
            Target(row.Remove,-1,false,delText);
            Rule(root,.067f,.936f,0);
            _records.Add(row);
            return row;
        }

        public void BindRecordNavigation(int count)
        {
            if (!_back || count < 0 || count > _records.Count) throw new ArgumentOutOfRangeException(nameof(count));
            _recordCount = count;
            // Express each record in viewport units. A CanvasScaler can resize during a camera
            // render without any Update/LateUpdate between the resize and that frame.
            int capacity = Mathf.Max(_style.visibleRecords,count);
            var content = RecordList.content;
            var scroll = content.anchoredPosition;
            content.anchorMin = new Vector2(0,1f-capacity/(float)_style.visibleRecords);
            content.anchorMax = Vector2.one;
            content.sizeDelta = Vector2.zero;
            content.anchoredPosition = count==0 ? Vector2.zero : scroll;
            for (int i = 0; i < count; ++i)
            {
                var row = _records[i];
                Place(row.Root,0,1,1f-(i+1f)/capacity,1f-i/(float)capacity);
                var prev = i > 0 ? _records[i-1].Primary : _back;
                var next = i+1 < count ? _records[i+1].Primary : _back;
                Link(row.Primary,prev,next,null,row.Remove.gameObject.activeSelf ? row.Remove : null);
                Link(row.Remove,prev,next,row.Primary);
            }
            Link(_back,count > 0 ? _records[count-1].Primary : null,count > 0 ? _records[0].Primary : null);
            _recordSelection = null;
            _previousPage = -1;
        }

        private void FollowRecord(GameObject selected)
        {
            if (!RecordList || !RecordList.viewport) return;
            var height = RecordList.viewport.rect.height / _style.visibleRecords;
            if (height < 1) return;
            if (Mathf.Abs(_recordHeight-height) > .1f)
            {
                _recordHeight = height;
                _recordSelection = null;
            }
            var length = Mathf.Max(0,_recordCount-_style.visibleRecords);
            if (_recordSelection != selected)
            {
                _recordSelection = selected;
                for (int i = 0; i < _recordCount; ++i)
                {
                    if (selected != _records[i].Primary.gameObject && selected != _records[i].Remove.gameObject) continue;
                    var start = Mathf.Clamp(i / _style.visibleRecords * _style.visibleRecords, 0, length);
                    RecordList.StopMovement();
                    RecordList.content.anchoredPosition = new Vector2(0, start * height);
                    break;
                }
            }
            var n = _style.visibleRecords;
            int total = Mathf.Max(1, (_recordCount+n-1)/n);
            int page = Mathf.Clamp(Mathf.RoundToInt(RecordList.content.anchoredPosition.y / (height*n))+1,1,total);
            if (page == _previousPage) return;
            _previousPage = page;
            _counter.text = $"{page:00} / {total:00}";
        }
    }
}
