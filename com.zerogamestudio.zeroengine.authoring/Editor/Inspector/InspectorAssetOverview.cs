using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace ZeroEngine.Inspector
{
    public readonly struct InspectorAssetCaption
    {
        public readonly string Title;
        public readonly string Context;

        public InspectorAssetCaption(string title, string context = null)
        {
            Title = title;
            Context = context;
        }
    }

    // A project supplies its own catalogue vocabulary. The package only reads captions and references.
    public static class InspectorAssetPresentation
    {
        private static readonly Dictionary<Type, Func<Object, InspectorAssetCaption>> Captions = new();
        private static readonly Dictionary<(Type, string), Func<string, Object>> Keys = new();
        private static readonly HashSet<Delegate> Reported = new();
        internal static int Revision { get; private set; }

        static InspectorAssetPresentation()
        {
            EditorApplication.projectChanged += Invalidate;
            Undo.undoRedoPerformed += Invalidate;
            ObjectChangeEvents.changesPublished += AssetsChanged;
        }

        public static void RegisterCaption<T>(Func<T, InspectorAssetCaption> caption) where T : Object
        {
            if (caption == null) throw new ArgumentNullException(nameof(caption));
            Captions[typeof(T)] = asset => caption((T)asset);
            Invalidate();
        }

        public static void RegisterReferenceKey<T>(string member, Func<string, Object> resolve) where T : Object
        {
            if (string.IsNullOrWhiteSpace(member)) throw new ArgumentException("A field name is required.", nameof(member));
            Keys[(typeof(T), ConfigFormLayout.MemberName(member))] = resolve ?? throw new ArgumentNullException(nameof(resolve));
            Invalidate();
        }

        public static void Invalidate() { unchecked { Revision++; } }

        private static void AssetsChanged(ref ObjectChangeEventStream changes)
        {
            for (int i = 0; i < changes.length; i++)
                if (changes.GetEventType(i) == ObjectChangeKind.ChangeAssetObjectProperties)
                {
                    Invalidate();
                    return;
                }
        }

        internal static InspectorAssetCaption Caption(Object asset)
        {
            if (!asset) return default;
            for (var type=asset.GetType(); type!=null; type=type.BaseType)
                if (Captions.TryGetValue(type,out var read))
                {
                    try { return read(asset); }
                    catch (Exception error) { Report(read,error,asset); return default; }
                }
            return default;
        }

        internal static Func<string,Object> KeyFor(Type type, string path)
        {
            string member = ConfigFormLayout.MemberName(path);
            for (; type!=null; type=type.BaseType)
                if (Keys.TryGetValue((type,member),out var read)) return read;
            return null;
        }

        internal static Object ResolveKey(Object source, string path, string value)
        {
            var read=KeyFor(source.GetType(),path);
            if (read==null) return null;
            try { return read(value); }
            catch (Exception error) { Report(read,error,source); return null; }
        }

        private static void Report(Delegate provider, Exception error, Object source)
        {
            if (Reported.Add(provider))
                Debug.LogWarning("Inspector 资源摘要读取失败。" + error.GetBaseException().Message,source);
        }

        internal static bool CanLink(SerializedProperty property, FieldInfo field)
        {
            if (property == null) return false;
            if (property.propertyType == SerializedPropertyType.ObjectReference) return true;
            if (property.propertyType == SerializedPropertyType.String)
                return KeyFor(property.serializedObject.targetObject.GetType(),property.propertyPath) != null;
            if (!property.isArray || field == null) return false;
            Type list = field.FieldType;
            var element = list.IsArray ? list.GetElementType() :
                list.IsGenericType && typeof(IList).IsAssignableFrom(list) ? list.GetGenericArguments()[0] : null;
            return element != null && typeof(Object).IsAssignableFrom(element);
        }
    }

    internal sealed class InspectorAssetOverview
    {
        internal readonly struct Link
        {
            internal readonly Object Target;
            internal readonly GUIContent Role, Name;
            internal readonly Texture Icon;
            internal Link(Object target, string role)
            {
                Target = target;
                string path = AssetDatabase.GetAssetPath(target);
                Role = new GUIContent(role);
                Name = new GUIContent(target.name, role + "\n" + target.name + (string.IsNullOrEmpty(path) ? "" : "\n"+path));
                Icon = AssetPreview.GetMiniThumbnail(target);
            }
        }

        private readonly List<Link> links = new();
        internal IReadOnlyList<Link> Links => links;
        internal InspectorAssetCaption Caption { get; private set; }
        internal string Title { get; private set; }
        internal bool HasCaption => !string.IsNullOrWhiteSpace(Caption.Title);
        private Object source, identity;
        private ConfigFormLayout template;
        private int sourceStamp, identityStamp, templateStamp, revision = -1, page;

        internal void Read(SerializedObject data, Object owner, ConfigFormLayout layout)
        {
            var target = data?.targetObject;
            if (!target || !owner || data.isEditingMultipleObjects)
            {
                links.Clear(); Caption = default; Title = null; source = identity = null; revision = -1; page = 0;
                return;
            }
            int values = EditorUtility.GetDirtyCount(target), names = EditorUtility.GetDirtyCount(owner);
            int style = layout ? EditorUtility.GetDirtyCount(layout) : 0;
            bool pending = data.hasModifiedProperties;
            if (!pending && target==source && owner==identity && layout==template && values==sourceStamp &&
                names==identityStamp && style==templateStamp && revision==InspectorAssetPresentation.Revision) return;
            if (!pending) data.UpdateIfRequiredOrScript();
            if (target!=source || owner!=identity || layout!=template) page=0;
            source=target; identity=owner; template=layout;
            sourceStamp=values; identityStamp=names; templateStamp=style;
            revision=pending ? -1 : InspectorAssetPresentation.Revision;
            Caption=InspectorAssetPresentation.Caption(owner);
            Title=HasCaption ? Caption.Title : ObjectNames.NicifyVariableName(owner.name);
            links.Clear();
            if (!layout || layout.groups==null) return;
            foreach (var group in layout.groups)
            {
                if (group?.fields==null) continue;
                foreach (var slot in group.fields)
                {
                    if (slot?.linkInSummary!=true || string.IsNullOrEmpty(slot.path)) continue;
                    using var field=data.FindProperty(slot.path);
                    if (field==null || field.hasMultipleDifferentValues) continue;
                    string role=string.IsNullOrWhiteSpace(slot.label) ? field.displayName : slot.label;
                    if (field.propertyType==SerializedPropertyType.ObjectReference)
                        Add(field.objectReferenceValue,role);
                    else if (field.propertyType==SerializedPropertyType.String)
                    {
                        if (!string.IsNullOrEmpty(field.stringValue))
                            Add(InspectorAssetPresentation.ResolveKey(target,slot.path,field.stringValue),role);
                    }
                    else if (field.isArray)
                    {
                        for (int i=0;i<field.arraySize;i++)
                        {
                            using var entry=field.GetArrayElementAtIndex(i);
                            if (entry.propertyType!=SerializedPropertyType.ObjectReference) break;
                            if (entry.objectReferenceValue)
                                Add(entry.objectReferenceValue,role+" "+(i+1));
                        }
                    }
                }
            }
        }

        private void Add(Object asset,string role)
        {
            if (asset) links.Add(new Link(asset,role));
        }

        internal static VisualElement Element(SerializedObject data,Object owner,ConfigFormLayout layout)
        {
            var overview = new InspectorAssetOverview();
            var view = new IMGUIContainer(() =>
            {
                if (!owner || data?.targetObject == null) return;
                overview.Read(data,owner,layout);
                overview.DrawCompactCaption();
                overview.DrawLinks();
            }) {name="ze-asset-overview"};
            return view;
        }

        internal void DrawCompactCaption()
        {
            if (!HasCaption || !identity) return;
            var row=EditorGUILayout.GetControlRect(false,25);
            if (Event.current.type!=EventType.Repaint) return;
            var label=new GUIContent(Title,identity.name+"\n"+Caption.Context);
            InspectorSection.Text(row,label,15,true,InspectorSection.Ink);
        }

        internal void DrawLinks()
        {
            if (links.Count==0) return;
            var bar=EditorGUILayout.GetControlRect(false,25);
            int capacity=Mathf.Clamp((int)((bar.width-8)/119),1,3);
            bool paging=links.Count>capacity;
            if (paging) capacity=Mathf.Clamp((int)((bar.width-48)/119),1,3);
            int pages=(links.Count+capacity-1)/capacity;
            page=Mathf.Clamp(page,0,pages-1);
            int start=page*capacity, count=Math.Min(capacity,links.Count-start);
            float width=Mathf.Max(1,(bar.width-(paging?44:0)-(count-1)*4)/count);
            for (int i=0;i<count;i++)
            {
                Link item=links[start+i];
                Rect cell=new(bar.x+i*(width+4),bar.y,width,bar.height);
                string key="ze-link-"+(start+i);
                GUI.SetNextControlName(key);
                if (GUI.Button(cell,new GUIContent("",item.Name.tooltip),GUIStyle.none) && item.Target)
                    EditorGUIUtility.PingObject(item.Target);
                EditorGUIUtility.AddCursorRect(cell,MouseCursor.Link);
                if (Event.current.type!=EventType.Repaint) continue;
                bool hot=cell.Contains(Event.current.mousePosition)||GUI.GetNameOfFocusedControl()==key;
                InspectorSection.Fill(cell, hot ? Color.Lerp(InspectorSection.Surface, ConfigFormPalette.Accent, .17f)
                    : InspectorSection.Surface, 3);
                if (item.Icon) GUI.DrawTexture(new Rect(cell.x+6,cell.center.y-7,14,14),item.Icon,ScaleMode.ScaleToFit);
                float x=cell.x+24, textWidth=Mathf.Max(0,cell.xMax-x-7);
                InspectorSection.Text(new Rect(x,cell.y,textWidth,cell.height),item.Name,11,true,
                    hot ? ConfigFormPalette.Accent : InspectorSection.Ink);
            }
            if (!paging) return;
            var back=new Rect(bar.xMax-42,bar.center.y-10,20,20);
            var next=new Rect(bar.xMax-20,back.y,20,20);
            using (new EditorGUI.DisabledScope(page==0))
                if (GUI.Button(back,new GUIContent("‹","上一页关联资源"),EditorStyles.miniButton)) page--;
            using (new EditorGUI.DisabledScope(page+1>=pages))
                if (GUI.Button(next,new GUIContent("›","下一页关联资源"),EditorStyles.miniButton)) page++;
        }
    }
}
