using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.Inspector
{
    internal static class ConfigFormPropertyDiff
    {
        internal readonly struct Row
        {
            internal readonly string Label, Before, After, BeforeDetail, AfterDetail;

            internal Row(string label, string before, string after, string beforeDetail = null, string afterDetail = null)
            {
                Label = label;
                Before = before;
                After = after;
                BeforeDetail = beforeDetail ?? before;
                AfterDetail = afterDetail ?? after;
            }
        }

        // Property handles live only for this page. Skipping unchanged branches also avoids opening native drawers.
        internal static List<Row> Page(SerializedProperty before, SerializedProperty after, int skip, int take, out bool more)
        {
            var rows = Walk(before, after, "", 0, new HashSet<(long, long)>()).Skip(skip).Take(take + 1).ToList();
            more = rows.Count > take;
            if (more) rows.RemoveAt(take);
            return rows;
        }

        private static IEnumerable<Row> Walk(SerializedProperty a, SerializedProperty b, string label, int depth,
            HashSet<(long, long)> visiting)
        {
            var sample = a ?? b;
            if (sample == null || a != null && b != null && SerializedProperty.DataEquals(a, b)) yield break;
            if (sample.propertyType == SerializedPropertyType.ObjectReference && a != null && b != null &&
                a.objectReferenceValue == a.serializedObject.targetObject && b.objectReferenceValue == b.serializedObject.targetObject) yield break;

            if (depth < 32 && sample.isArray && sample.propertyType != SerializedPropertyType.String)
            {
                int left = a?.arraySize ?? 0, right = b?.arraySize ?? 0;
                if (left != right) yield return new Row(Join(label, "数量"), left.ToString(), right.ToString());
                for (int index = 0; index < Math.Max(left, right); index++)
                {
                    using var prior = index < left ? a.GetArrayElementAtIndex(index) : null;
                    using var next = index < right ? b.GetArrayElementAtIndex(index) : null;
                    foreach (var row in Walk(prior, next, Join(label, $"第 {index + 1} 项"), depth + 1, visiting)) yield return row;
                }
                yield break;
            }

            bool managed = sample.propertyType == SerializedPropertyType.ManagedReference;
            if (managed && a?.managedReferenceFullTypename != b?.managedReferenceFullTypename)
            {
                yield return new Row(Join(label, "类型"), a?.managedReferenceFullTypename ?? "—", b?.managedReferenceFullTypename ?? "—");
                yield break;
            }
            if (depth < 32 && (sample.propertyType == SerializedPropertyType.Generic || managed))
            {
                var key = managed ? (a?.managedReferenceId ?? -1L, b?.managedReferenceId ?? -1L) : default;
                if (managed && !visiting.Add(key)) yield break;
                try
                {
                    using var child = sample.Copy();
                    if (child.NextVisible(true) && child.depth == sample.depth + 1)
                    {
                        do
                        {
                            using var peer = (a == null || b == null) ? null : b.serializedObject.FindProperty(child.propertyPath);
                            var prior = a != null ? child : null;
                            var next = a == null ? child : peer;
                            foreach (var row in Walk(prior, next, Join(label, child.displayName), depth + 1, visiting)) yield return row;
                        } while (child.NextVisible(false) && child.depth == sample.depth + 1);
                        yield break;
                    }
                }
                finally { if (managed) visiting.Remove(key); }
            }

            if (a != null && b != null && sample.propertyType == SerializedPropertyType.AnimationCurve)
            {
                var left = a.animationCurveValue;
                var right = b.animationCurveValue;
                foreach (var row in CompareKeys(label, "关键帧", left.keys, right.keys, Key)) yield return row;
                if (left.preWrapMode != right.preWrapMode) yield return new Row(Join(label, "前循环"), left.preWrapMode.ToString(), right.preWrapMode.ToString());
                if (left.postWrapMode != right.postWrapMode) yield return new Row(Join(label, "后循环"), left.postWrapMode.ToString(), right.postWrapMode.ToString());
                yield break;
            }
            if (a != null && b != null && sample.propertyType == SerializedPropertyType.Gradient)
            {
                var left = a.gradientValue;
                var right = b.gradientValue;
                foreach (var row in CompareKeys(label, "色标", left.colorKeys, right.colorKeys,
                    key => FormattableString.Invariant($"{key.time:R} · {key.color.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}"))) yield return row;
                foreach (var row in CompareKeys(label, "透明度", left.alphaKeys, right.alphaKeys,
                    key => FormattableString.Invariant($"{key.time:R} · {key.alpha:R}"))) yield return row;
                if (left.mode != right.mode) yield return new Row(Join(label, "混合模式"), left.mode.ToString(), right.mode.ToString());
                if (left.colorSpace != right.colorSpace) yield return new Row(Join(label, "色彩空间"), left.colorSpace.ToString(), right.colorSpace.ToString());
                yield break;
            }

            string priorText = a == null ? "—" : ConfigFormValueDraft.Describe(a);
            string nextText = b == null ? "—" : ConfigFormValueDraft.Describe(b);
            string Short(SerializedProperty prop, string full) => prop != null && prop.propertyType == SerializedPropertyType.ObjectReference &&
                prop.objectReferenceValue ? prop.objectReferenceValue.name : full;
            string leftText = Short(a, priorText), rightText = Short(b, nextText);
            if (leftText == rightText && priorText != nextText) { leftText = priorText; rightText = nextText; }
            yield return new Row(string.IsNullOrEmpty(label) ? sample.displayName : label, leftText, rightText, priorText, nextText);
        }

        private static IEnumerable<Row> CompareKeys<T>(string label, string kind, T[] left, T[] right, Func<T, string> describe)
        {
            for (int index = 0; index < Math.Max(left.Length, right.Length); index++)
            {
                string before = index < left.Length ? describe(left[index]) : "—";
                string after = index < right.Length ? describe(right[index]) : "—";
                if (before != after) yield return new Row(Join(label, $"{kind} {index + 1}"), before, after);
            }
        }

        private static string Key(Keyframe key) => FormattableString.Invariant(
            $"t {key.time:R} · 值 {key.value:R} · 切线 {key.inTangent:R}/{key.outTangent:R} · 权重 {key.inWeight:R}/{key.outWeight:R} ({key.weightedMode})");

        private static string Join(string parent, string child) => string.IsNullOrEmpty(parent) ? child : $"{parent} › {child}";
    }
}
