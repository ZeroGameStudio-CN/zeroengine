using System;
using System.Globalization;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using ZeroEngine.EditorUI.Toolkit;

namespace ZeroEngine.Inspector
{
    // Explicit widget layouts use retained controls on a single native target. Odin owns its
    // existing ValueEntry callbacks. Prefab overrides and foreign drawers keep the native host.
    internal sealed partial class InspectorFieldBinding
    {
        // A delayed control stages only its own property. Disposing the private
        // stream also drops a partial edit when a setter throws before Apply.
        internal static bool ApplyIsolated(SerializedObject source, string path, Func<SerializedProperty, bool> edit)
        {
            if (source.hasModifiedProperties || source.isEditingMultipleObjects || !source.targetObject)
                return false;
            using var staging = new SerializedObject(source.targetObject);
            using var property = staging.FindProperty(path);
            if (property == null || !edit(property) || source.hasModifiedProperties) return false;
            bool changed = staging.ApplyModifiedProperties();
            if (!source.hasModifiedProperties) source.UpdateIfRequiredOrScript();
            return changed;
        }

        private VisualElement Retained(SerializedObject source, string label)
        {
            if (source.isEditingMultipleObjects || Display.widget == InspectorWidget.Position ||
                PrefabUtility.IsPartOfPrefabInstance(source.targetObject))
                return null;
            using var initial = source.FindProperty(Path);
            if (initial == null || initial.hasMultipleDifferentValues) return null;
            object observed = Read(initial);
            if (!Drawable(observed)) return null;

            var row = Block("cfg-control");
            row.name = "ze-widget-" + Path;
            row.userData = Path;
            row.AddToClassList("cfg-property");
            var body = Block("cfg-control-body");
            if (!string.IsNullOrEmpty(label)) row.Add(Text(label, "cfg-control-label"));
            else row.AddToClassList("cfg-no-caption");
            row.Add(body);
            var controls = Block("cfg-edit-controls");
            body.Add(controls);
            Action<object> render = null;

            Label notice = null;
            Button acknowledge = null;
            bool writing = false;
            bool waitingForReload = false;

            bool EditingNumber()
            {
                for (var focused = row.focusController?.focusedElement as VisualElement;
                     focused != null && row.Contains(focused); focused = focused.parent)
                {
                    if (focused is FloatField || focused is IntegerField) return true;
                }
                return false;
            }

            void Explain(string message)
            {
                if (notice == null)
                {
                    if (message == null) return;
                    notice = Text(message, "cfg-edit-warning");
                    notice.name = "edit-warning";
                    body.Add(notice);
                    acknowledge = ZeTheme.CreateButton("重新读取", () =>
                    {
                        if (!source.targetObject || row.panel == null) return;
                        if (source.hasModifiedProperties)
                        {
                            Explain("另有未应用的编辑。请先确认原编辑，再重试。");
                            return;
                        }
                        // Acknowledge before enabling another write. An unrelated pending
                        // edit must be resolved by its owner, never applied or discarded here.
                        waitingForReload = false;
                        try
                        {
                            ReadBack(true);
                            Explain(null);
                        }
                        catch
                        {
                            waitingForReload = true;
                            throw;
                        }
                    }, ZeButtonVariant.Secondary, small: true, tooltip: "放弃当前输入，重新读取这一项。");
                    acknowledge.name = "acknowledge-source";
                    acknowledge.style.alignSelf = Align.FlexStart;
                    body.Add(acknowledge);
                }
                waitingForReload = message != null;
                controls.SetEnabled(!waitingForReload);
                notice.text = message ?? "";
                var visibility = message == null ? DisplayStyle.None : DisplayStyle.Flex;
                notice.style.display = visibility;
                acknowledge.style.display = visibility;
            }

            void Show(SerializedProperty p, bool explicitInput)
            {
                if (waitingForReload) return;
                object value = p == null ? null : Read(p);
                bool valid = Drawable(value);
                row.SetEnabled(valid && p.editable && !p.hasMultipleDifferentValues);
                if (!valid) return;
                if (!explicitInput && EditingNumber())
                {
                    // A delayed field owns its buffer until Enter or focus loss. Keep
                    // the original value for the subsequent compare-and-set.
                    if (!Equals(value, observed)) Explain("源值已变化。当前输入未写入，请重新核对。");
                    return;
                }
                observed = value;
                render(value);
            }

            void ReadBack(bool afterInput)
            {
                if (waitingForReload || row.panel == null || !source.targetObject) return;
                if (!source.hasModifiedProperties) source.UpdateIfRequiredOrScript();
                using var current = source.FindProperty(Path);
                Show(current, afterInput);
            }

            void Write(object next)
            {
                if (writing || waitingForReload || !source.targetObject || row.panel == null || !row.enabledInHierarchy) return;
                writing = true;
                try
                {
                    if (source.hasModifiedProperties)
                    {
                        Explain("另有未应用的编辑。请先确认原编辑，再重试。");
                        return;
                    }
                    source.UpdateIfRequiredOrScript();
                    using var field = source.FindProperty(Path);
                    if (field == null) { row.SetEnabled(false); return; }
                    if (!Equals(Read(field), observed))
                        Explain("源值已变化。当前输入未写入，请重新核对。");
                    else if (!Drawable(next))
                        Explain("请输入有限的数值。");
                    else if (!Equals(observed, next))
                    {
                        bool applied = ApplyIsolated(source, Path, staged => Commit(staged, observed, next));
                        Explain(applied ? null : "字段没有写入。请核对后重新读取。");
                    }
                }
                catch (Exception error)
                {
                    Explain("编辑中断，请核对后重新读取。" + error.Message);
                }
                finally
                {
                    writing = false;
                    // A refused edit retains its buffer. Only the user's explicit re-read
                    // resumes tracking and refreshes the expected value.
                    if (!waitingForReload) ReadBack(true);
                }
            }

            switch (Display.widget)
            {
                case InspectorWidget.Interval:
                    render = Interval(controls, Write);
                    break;
                case InspectorWidget.Meter:
                    render = Meter(controls, Write);
                    break;
                case InspectorWidget.Switch:
                {
                    row.AddToClassList("cfg-control--switch");
                    var toggle = new Toggle { name = "value" };
                    toggle.RegisterValueChangedCallback(evt => Write(evt.newValue));
                    controls.Add(toggle);
                    render = value => toggle.SetValueWithoutNotify((bool)value);
                    break;
                }
                case InspectorWidget.Segments:
                    render = Choices(controls, initial, Write);
                    break;
                default: return null;
            }

            Show(initial, true);
            row.AddManipulator(new ContextualMenuManipulator(evt => PopulateRetainedContextMenu(
                evt.menu,
                () => observed,
                Write,
                () => row.panel != null && row.enabledInHierarchy && !waitingForReload && !writing &&
                      source.targetObject != null && !source.hasModifiedProperties)));
            row.TrackPropertyValue(initial, p => { if (!writing) Show(p, false); });
            row.RegisterCallback<FocusOutEvent>(_ => row.schedule.Execute(() => ReadBack(false)));
            if (Display.widget != InspectorWidget.Switch)
                ZeTheme.AttachContainerScope(row, 272f, "cfg-compact-control");
            return row;
        }

        internal string FormatClipboardValue(object value)
        {
            if (!Drawable(value)) return null;
            if (value is bool b) return b ? "true" : "false";
            if (value is int i) return i.ToString(CultureInfo.InvariantCulture);
            if (value is float f) return f.ToString("R", CultureInfo.InvariantCulture);
            if (value is Vector2 v)
                return string.Format(CultureInfo.InvariantCulture, "Vector2({0:R}, {1:R})", v.x, v.y);
            if (memberType.IsEnum)
                return Enum.GetName(memberType, value) ?? value.ToString();
            return null;
        }

        internal bool TryParseClipboardValue(string text, out object parsed)
        {
            parsed = null;
            if (string.IsNullOrWhiteSpace(text)) return false;
            string trimmed = text.Trim();

            if (memberType == typeof(bool))
            {
                if (bool.TryParse(trimmed, out bool b)) { parsed = b; return true; }
                if (trimmed == "1") { parsed = true; return true; }
                if (trimmed == "0") { parsed = false; return true; }
                return false;
            }

            if (memberType == typeof(int))
            {
                if (!int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i))
                    return false;
                parsed = i;
                return true;
            }

            if (memberType == typeof(float))
            {
                if (!float.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out float f) ||
                    !InspectorDisplay.Finite(f))
                    return false;
                parsed = f;
                return true;
            }

            if (memberType == typeof(Vector2))
            {
                string body = trimmed;
                if (body.StartsWith("Vector2", StringComparison.OrdinalIgnoreCase))
                    body = body.Substring("Vector2".Length).Trim();
                if (body.StartsWith("(", StringComparison.Ordinal) && body.EndsWith(")", StringComparison.Ordinal))
                    body = body.Substring(1, body.Length - 2);
                string[] parts = body.Split(',');
                if (parts.Length != 2) return false;
                if (!float.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float x) ||
                    !float.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float y) ||
                    !InspectorDisplay.Finite(x) || !InspectorDisplay.Finite(y))
                    return false;
                parsed = new Vector2(x, y);
                return true;
            }

            if (memberType.IsEnum && enumNames != null)
            {
                for (int i = 0; i < enumNames.Length; i++)
                {
                    if (string.Equals(enumNames[i], trimmed, StringComparison.OrdinalIgnoreCase))
                    {
                        parsed = Enum.Parse(memberType, enumNames[i]);
                        return true;
                    }
                }
                if (enumDisplayNames != null)
                {
                    for (int i = 0; i < enumDisplayNames.Length && i < enumNames.Length; i++)
                    {
                        if (string.Equals(enumDisplayNames[i], trimmed, StringComparison.OrdinalIgnoreCase))
                        {
                            parsed = Enum.Parse(memberType, enumNames[i]);
                            return true;
                        }
                    }
                }
                if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx) &&
                    idx >= 0 && idx < enumNames.Length)
                {
                    parsed = Enum.Parse(memberType, enumNames[idx]);
                    return true;
                }
            }

            return false;
        }

        internal void PopulateRetainedContextMenu(
            DropdownMenu menu,
            Func<object> readCurrent,
            Action<object> writeProposed,
            Func<bool> canWrite)
        {
            if (menu == null) return;

            object current = readCurrent != null ? readCurrent() : null;
            string formatted = FormatClipboardValue(current);
            menu.AppendAction(
                "复制",
                _ =>
                {
                    if (!string.IsNullOrEmpty(formatted))
                        EditorGUIUtility.systemCopyBuffer = formatted;
                },
                !string.IsNullOrEmpty(formatted)
                    ? DropdownMenuAction.Status.Normal
                    : DropdownMenuAction.Status.Disabled);

            bool writable = canWrite != null && canWrite();
            bool canPaste = writable && TryParseClipboardValue(EditorGUIUtility.systemCopyBuffer, out object candidate) && Drawable(candidate);
            menu.AppendAction(
                "粘贴",
                _ =>
                {
                    if (canWrite != null && canWrite() &&
                        TryParseClipboardValue(EditorGUIUtility.systemCopyBuffer, out object parsed) &&
                        Drawable(parsed))
                    {
                        writeProposed?.Invoke(parsed);
                    }
                },
                canPaste ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled);

            menu.AppendSeparator();
            menu.AppendAction(
                "复制属性路径",
                _ => EditorGUIUtility.systemCopyBuffer = Path,
                !string.IsNullOrEmpty(Path)
                    ? DropdownMenuAction.Status.Normal
                    : DropdownMenuAction.Status.Disabled);
        }

        private Action<object> Interval(VisualElement body, Action<object> write)
        {
            var line = Block("cfg-control-line");
            body.Add(line);
            var left = new FloatField { name = "low", isDelayed = true, tooltip = "下端数值" };
            var right = new FloatField { name = "high", isDelayed = true, tooltip = "上端数值" };
            line.Add(left);
            line.Add(Text("–", "cfg-control-unit"));
            line.Add(right);
            Unit(line);
            var slider = new MinMaxSlider(Display.minimum, Display.maximum, Display.minimum, Display.maximum)
                { name = "interval" };
            slider.AddToClassList("cfg-interval");
            body.Add(slider);
            var selection = slider.Q(className: "unity-min-max-slider__dragger");
            if (selection != null) selection.style.backgroundColor = Display.Ink;

            Vector2 last = default;
            left.RegisterValueChangedCallback(evt => write(new Vector2(evt.newValue, last.y)));
            right.RegisterValueChangedCallback(evt => write(new Vector2(last.x, evt.newValue)));
            slider.RegisterValueChangedCallback(evt => write(evt.newValue));
            return value =>
            {
                last = (Vector2)value;
                bool ordered = last.x <= last.y && last.x >= Display.minimum && last.y <= Display.maximum;
                slider.SetEnabled(ordered);
                slider.tooltip = ordered ? "" : "请先在数值框调整上下端，滑杆不会修正越界或倒置的区间。";
                left.SetValueWithoutNotify(last.x);
                right.SetValueWithoutNotify(last.y);
                // The bar visualizes the interval. It must never sort or clamp the stored value on read.
                slider.SetValueWithoutNotify(new Vector2(
                    Mathf.Clamp(Mathf.Min(last.x, last.y), Display.minimum, Display.maximum),
                    Mathf.Clamp(Mathf.Max(last.x, last.y), Display.minimum, Display.maximum)));
            };
        }

        private void Unit(VisualElement line)
        {
            if (!string.IsNullOrWhiteSpace(Display.unit))
                line.Add(Text(Display.unit, "cfg-control-unit"));
        }

        private Action<object> Meter(VisualElement body, Action<object> write)
        {
            var line = Block("cfg-control-line");
            body.Add(line);
            var slider = new Slider(Display.minimum, Display.maximum) { name = "meter" };
            line.Add(slider);
            var active = Block("cfg-meter-progress");
            active.style.backgroundColor = Display.Ink;
            active.pickingMode = PickingMode.Ignore;
            slider.Q(className: "unity-base-slider__tracker")?.Add(active);

            bool integral = memberType == typeof(int);
            Action<object> render;
            if (integral)
            {
                var field = new IntegerField { name = "number", isDelayed = true };
                field.RegisterValueChangedCallback(evt => write(evt.newValue));
                line.Add(field);
                render = value => field.SetValueWithoutNotify((int)value);
            }
            else
            {
                var field = new FloatField { name = "number", isDelayed = true };
                field.RegisterValueChangedCallback(evt => write(evt.newValue));
                line.Add(field);
                render = value => field.SetValueWithoutNotify((float)value);
            }
            Unit(line);
            slider.RegisterValueChangedCallback(evt =>
            {
                if (integral) write((int)Math.Clamp(Math.Round((double)evt.newValue), int.MinValue, int.MaxValue));
                else write(evt.newValue);
            });
            return value =>
            {
                render(value);
                float number = Mathf.Clamp(Convert.ToSingle(value, CultureInfo.InvariantCulture), Display.minimum, Display.maximum);
                slider.SetValueWithoutNotify(number);
                active.style.width = Length.Percent(100f * Mathf.InverseLerp(Display.minimum, Display.maximum, number));
            };
        }

        private Action<object> Choices(VisualElement body, SerializedProperty initial, Action<object> write)
        {
            bool boolean = memberType == typeof(bool);
            string[] captions = boolean ? new[] { "关", "开" } : initial.enumDisplayNames;
            object At(int i) => boolean ? (object)(i == 1) : Enum.Parse(memberType, enumNames[i]);
            int Index(object v) => boolean ? ((bool)v ? 1 : 0) : Array.IndexOf(enumNames, Enum.GetName(memberType, v));

            if (captions.Length > 4 || captions.Sum(s => s.Length) > 20)
            {
                string Name(int i) => i >= 0 && i < captions.Length ? captions[i] : "";
                var popup = new PopupField<int>(Enumerable.Range(0, captions.Length).ToList(), 0, Name, Name)
                    { name = "value" };
                popup.RegisterValueChangedCallback(evt =>
                {
                    if ((uint)evt.newValue < (uint)captions.Length) write(At(evt.newValue));
                });
                body.Add(popup);
                return value => popup.SetValueWithoutNotify(Index(value));
            }

            var options = Block("cfg-choice-line");
            body.Add(options);
            var buttons = new Button[captions.Length];
            for (int i = 0; i < buttons.Length; i++)
            {
                int option = i;
                var button = new Button(() => write(At(option)))
                    { text = captions[i], tooltip = captions[i], name = "choice-" + i, enableRichText = false };
                buttons[i] = button;
                options.Add(button);
            }
            return value =>
            {
                int selected = Index(value);
                for (int i = 0; i < buttons.Length; i++)
                {
                    var b = buttons[i];
                    b.EnableInClassList("cfg-picked", i == selected);
                    if (i == selected)
                    {
                        Color ink = Display.Ink;
                        b.style.backgroundColor = ink;
                        float lum = 0.2126f * ink.r + 0.7152f * ink.g + 0.0722f * ink.b;
                        b.style.color = lum > 0.45f ? new Color(0.08f, 0.1f, 0.14f, 1f) : Color.white;
                    }
                    else
                    {
                        b.style.backgroundColor = StyleKeyword.Null;
                        b.style.color = StyleKeyword.Null;
                    }
                }
            };
        }

        private static VisualElement Block(string className)
        {
            var element = new VisualElement();
            element.AddToClassList(className);
            return element;
        }

        private static Label Text(string text, string className)
        {
            var label = new Label(text ?? string.Empty) { enableRichText = false };
            label.AddToClassList(className);
            return label;
        }
    }
}
