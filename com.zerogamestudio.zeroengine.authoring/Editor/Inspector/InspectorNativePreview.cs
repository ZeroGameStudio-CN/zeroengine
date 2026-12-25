using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using UnityEditor.UIElements;

namespace ZeroEngine.Inspector
{
    internal static class InspectorNativePreview
    {
        internal static VisualElement For(SerializedObject source,SerializedProperty property,FieldInfo member,PropertyField native)
        {
            if(source.isEditingMultipleObjects || member==null)return null;
            var type=member.FieldType;
            var clipMember=InspectorCharts.PrimaryClip(type);
            bool rectangle=type==typeof(Rect)||type==typeof(RectInt);
            if(!rectangle && type!=typeof(AudioClip) && clipMember==null)return null;
            string path=property.propertyPath;
            string previewPath=clipMember==null?path:path+"."+clipMember.Name;
            var row=new VisualElement {userData=path,tooltip=property.tooltip};
            row.AddToClassList("cfg-property");row.Add(native);
            var chart=new IMGUIContainer(()=>
            {
                if(source.targetObject==null)return;
                using var item=source.FindProperty(previewPath);
                if(item==null || item.hasMultipleDifferentValues)return;
                switch(item.propertyType)
                {
                    case SerializedPropertyType.Rect:
                        var r=item.rectValue; InspectorCharts.DrawRect(r.position,r.size,InspectorCharts.IsCentered(member));break;
                    case SerializedPropertyType.RectInt:
                        var ri=item.rectIntValue; InspectorCharts.DrawRect(ri.position,ri.size,InspectorCharts.IsCentered(member));break;
                    case SerializedPropertyType.ObjectReference when item.objectReferenceValue is AudioClip clip:
                        InspectorCharts.DrawAudio(clip);break;
                }
            });
            row.Add(chart);
            row.TrackPropertyValue(property,_=>{chart.MarkDirtyLayout();chart.MarkDirtyRepaint();});
            return row;
        }
    }
}
