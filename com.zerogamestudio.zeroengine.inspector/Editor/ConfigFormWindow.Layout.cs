using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using static ZeroEngine.Inspector.InspectorFieldView;

namespace ZeroEngine.Inspector
{
    internal sealed partial class ConfigFormWindow
    {
        private VisualElement BuildLayoutPane(ConfigFormResolution resolution, bool fullWidth)
        {
            var pane = new VisualElement();
            pane.AddToClassList("cfg-pane");
            pane.AddToClassList("cfg-layout");
            pane.EnableInClassList("cfg-layout-full", fullWidth);
            var header = PaneHeader("字段编排");
            header.Add(ActionButton("添加分组", () => EditLayout("添加表单分组",
                () => draft.groups.Add(new ConfigFormGroup { label = "新分组" })), "add-group"));
            pane.Add(header);

            header.SetEnabled(IsCompatible);
            var cover = new VisualElement();
            cover.AddToClassList("cfg-row");
            cover.SetEnabled(IsCompatible);
            var category = new TextField { value = draft.assetKind ?? "", isDelayed = true, tooltip = "摘要中显示的资源类型，例如技能或武器" };
            category.label = "资源类型";
            category.AddToClassList("cfg-grow");
            category.RegisterValueChangedCallback(change => EditLayout("修改资源类型标签", () => draft.assetKind = change.newValue.Trim()));
            cover.Add(category);
            var palette = new ToolbarMenu { text = "封面色", tooltip = "摘要图标底色与关键数值颜色" };
            string[] colors = { "Unity 蓝", "琥珀", "紫罗兰", "青蓝" };
            foreach (InspectorTone tone in Enum.GetValues(typeof(InspectorTone)))
                palette.menu.AppendAction(colors[(int)tone], _ => EditLayout("修改封面色", () => draft.coverTone = tone),
                    _ => draft.coverTone == tone ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            cover.Add(palette);
            pane.Add(cover);
            var find = new VisualElement();
            find.AddToClassList("cfg-layout-search");
            var search = new ToolbarSearchField { name = "layout-search", tooltip = "按字段名、原生路径或分组查找" };
            search.AddToClassList("cfg-layout-find-field");
            search.SetValueWithoutNotify(layoutQuery);
            find.Add(search);
            var matches = new Label { name = "layout-search-count" };
            matches.AddToClassList("cfg-search-count");
            find.Add(matches);
            pane.Add(find);

            var scroll = new ScrollView { name = "layout-groups", viewDataKey = "config-form-layout-scroll" };
            scroll.SetEnabled(IsCompatible);
            scroll.AddToClassList("cfg-scroll");
            var cards = new List<VisualElement>();
            foreach (var group in draft.groups)
            {
                if (group == null)
                {
                    cards.Add(new Button(() => EditLayout("移除空分组", () => draft.groups.Remove(null)))
                    { text = "移除失效分组" });
                    continue;
                }

                cards.Add(BuildGroup(group, resolution));
            }

            var unassigned = new VisualElement();
            unassigned.AddToClassList("cfg-group");
            unassigned.AddToClassList("cfg-unassigned");
            var title = new Label("未分组");
            title.AddToClassList("cfg-group-name");
            unassigned.Add(title);
            foreach (var field in resolution.Unassigned)
                unassigned.Add(BuildSlot(null, null, field, resolution));

            var detach = DropArea("拖到此处取消分组");
            AddDropTarget(detach, null, 0);
            unassigned.Add(detach);
            cards.Add(unassigned);
            if (fullWidth)
            {
                for (int index = 0; index < cards.Count; index += 2)
                {
                    var row = new VisualElement();
                    row.AddToClassList("cfg-card-row");
                    cards[index].AddToClassList("cfg-grid-card");
                    row.Add(cards[index]);
                    if (index + 1 < cards.Count)
                    {
                        cards[index + 1].AddToClassList("cfg-grid-card");
                        cards[index + 1].AddToClassList("cfg-grid-card-second");
                        row.Add(cards[index + 1]);
                    }
                    scroll.Add(row);
                }
            }
            else
            {
                foreach (var card in cards) scroll.Add(card);
            }

            pane.Add(scroll);
            pane.Add(TemplateFooter(resolution));
            search.RegisterValueChangedCallback(change =>
            {
                layoutQuery = change.newValue;
                FilterRows();
            });
            FilterRows();
            return pane;

            void FilterRows()
            {
                var terms = ConfigFormFieldQuery.Terms(layoutQuery);
                int visible = 0;
                scroll.Query<VisualElement>(className: "cfg-slot").ForEach(row =>
                {
                    bool show = ConfigFormFieldQuery.Matches(terms, (string[])row.userData);
                    row.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
                    if (show) visible++;
                });
                matches.text = visible == 0 ? "无匹配字段" : $"{visible} 项";
            }
        }

        private VisualElement BuildGroup(ConfigFormGroup group, ConfigFormResolution resolution)
        {
            var box = new VisualElement();
            box.AddToClassList("cfg-group");

            var heading = new VisualElement();
            heading.AddToClassList("cfg-row");
            heading.AddToClassList("cfg-group-header");
            var title = new TextField { value = group.label ?? "", isDelayed = true, tooltip = "点击重命名分组" };
            title.AddToClassList("cfg-grow");
            title.AddToClassList("cfg-inline-name");
            title.AddToClassList("cfg-inline-group");
            title.RegisterValueChangedCallback(change =>
            {
                if (draft && draft.groups.Contains(group))
                    EditLayout("重命名表单分组", () => group.label = change.newValue);
            });
            heading.Add(title);

            var groupMenu = new ToolbarMenu { text = "⋯", tooltip = "分组操作" };
            groupMenu.AddToClassList("cfg-menu");
            groupMenu.menu.AppendAction("短字段并排", _ => EditLayout("切换短字段排列", () => group.pairShortFields = !group.pairShortFields),
                _ => group.pairShortFields ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            foreach (InspectorSectionRole role in Enum.GetValues(typeof(InspectorSectionRole)))
                groupMenu.menu.AppendAction("分组图标/" + InspectorSection.Caption(role),
                    _ => EditLayout("修改分组图标", () => group.role = role),
                    _ => group.role == role ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            groupMenu.menu.AppendSeparator();
            int index = draft.groups.IndexOf(group);
            if (index > 0) groupMenu.menu.AppendAction("上移分组", _ => MoveGroup(group, -1));
            if (index < draft.groups.Count - 1) groupMenu.menu.AppendAction("下移分组", _ => MoveGroup(group, 1));
            groupMenu.menu.AppendAction("移除分组", _ => EditLayout("移除表单分组", () => draft.groups.Remove(group)));
            heading.Add(groupMenu);
            box.Add(heading);

            int slotIndex = 0;
            if (group.fields != null)
            {
                foreach (var slot in group.fields)
                {
                    var field = ResolveSlot(slot, resolution);
                    var row = BuildSlot(group, slot, field, resolution);
                    string fieldName = string.IsNullOrEmpty(field.Path) ? slot?.path ?? "空字段" : DisplayLabel(slot, field);
                    AddDropTarget(row, group, slotIndex++, fieldName);
                    box.Add(row);
                }
            }

            var tail = DropArea(slotIndex == 0 ? "拖入字段" : "");
            tail.name = $"layout-drop-{draft.groups.IndexOf(group)}";
            if (slotIndex > 0) tail.AddToClassList("cfg-drop-slim");
            AddDropTarget(tail, group, slotIndex);
            box.Add(tail);
            return box;
        }

        private VisualElement BuildSlot(ConfigFormGroup group, ConfigFormSlot slot,
            ConfigFormField field, ConfigFormResolution resolution)
        {
            bool valid = !string.IsNullOrEmpty(field.Path);
            bool canMove = valid && (group != null || !PathUsedElsewhere(field.Path));
            var row = new VisualElement();
            row.AddToClassList("cfg-row");
            row.AddToClassList("cfg-slot");
            row.userData = new[] { field.Label, field.Path, slot?.label, slot?.path, group?.label };

            if (canMove)
            {
                var grip = new Label("≡") { focusable = true, tooltip = "拖到另一分组或插到字段之前，Esc 取消" };
                grip.AddToClassList("cfg-grip");
                BindGrip(grip, new FieldDrag(this, layoutRevision, group, slot, field));
                row.Add(grip);
            }

            if (group != null && slot != null && valid)
            {
                var label = new TextField
                {
                    value = DisplayLabel(slot, field), isDelayed = true, tooltip = "点击更改显示名称"
                };
                label.AddToClassList("cfg-grow");
                label.AddToClassList("cfg-inline-name");
                label.RegisterValueChangedCallback(change =>
                {
                    if (draft && draft.groups.Contains(group) && group.fields.Contains(slot))
                        EditLayout("重命名表单字段", () => slot.label = change.newValue);
                });
                row.Add(label);
            }
            else
            {
                var label = new Label(valid ? field.Label : slot?.path ?? "空字段");
                label.AddToClassList("cfg-grow");
                label.AddToClassList("cfg-field-name");
                row.Add(label);
                if (!valid && group != null)
                {
                    var status = new Label("待重绑");
                    status.AddToClassList("cfg-slot-status");
                    row.Add(status);
                }
            }

            if (valid && slot != null)
            {
                using var property = values.FindProperty(field.Path);
                if (slot.pinned || ConfigFormLayout.CanPin(property))
                {
                    string action = slot.pinned ? "移出常用参数" : "加入常用参数";
                    var pin = ActionButton(slot.pinned ? "★" : "☆",
                        () => EditLayout(action, () => slot.pinned = !slot.pinned), "layout-pin", action);
                    pin.AddToClassList("cfg-pin");
                    pin.EnableInClassList("cfg-pin-active", slot.pinned);
                    row.Add(pin);
                }
            }

            bool canLink = false;
            VisualElement displayEditor = null;
            if (valid && group != null && slot != null)
            {
                using var property = values.FindProperty(field.Path);
                var member = ConfigFormSuggestedLayout.FindField(values.targetObject.GetType(),field.Path);
                canLink = InspectorAssetPresentation.CanLink(property, member);
                var choices = InspectorWidgetCatalog.Options(property, member);
                if (choices.Length > 1 || slot.display.widget != InspectorWidget.Default)
                {
                    var widgetBtn = ActionButton(slot.display.widget==InspectorWidget.Default ? "控件" : InspectorWidgetCatalog.Caption(slot.display.widget),
                        () => {editingDisplay=editingDisplay==slot.path?null:slot.path;Refresh();}, "widget-edit-"+slot.path, "设置这个字段的显示控件");
                    widgetBtn.AddToClassList("cfg-widget-btn");
                    row.Add(widgetBtn);
                    if (editingDisplay == slot.path)
                        displayEditor = InspectorWidgetDesigner.Build(slot.display, choices,
                            choices.ToDictionary(kind => kind, kind => InspectorWidgetCatalog.Default(kind, property)), choice =>
                        {
                            if (!draft || !draft.groups.Contains(group) || !group.fields.Contains(slot)) return;
                            editingDisplay=null;
                            EditLayout("设置 Inspector 字段控件",()=>slot.display=choice);
                        });
                }
                else
                {
                    var spacer = new VisualElement { pickingMode = PickingMode.Ignore };
                    spacer.AddToClassList("cfg-widget-spacer");
                    row.Add(spacer);
                }
            }
            var menu = new ToolbarMenu { text = "⋯", tooltip = "字段操作" };
            menu.AddToClassList("cfg-menu");
            if (canLink || slot?.linkInSummary==true)
                menu.menu.AppendAction("在首屏显示关联资源", _ => EditLayout("修改首屏关联资源", () => slot.linkInSummary=!slot.linkInSummary),
                    _ => slot.linkInSummary ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            if (canMove)
            {
                var item = new FieldDrag(this, layoutRevision, group, slot, field);
                foreach (var destination in draft.groups)
                {
                    if (destination == null || destination == group) continue;
                    menu.menu.AppendAction("移至 " + GroupName(destination),
                        _ => MoveField(item, destination, destination.fields?.Count ?? 0));
                }
            }
            else if (!valid && slot != null)
            {
                foreach (var candidate in resolution.Unassigned)
                {
                    if (candidate.Signature != slot.signature || PathUsedElsewhere(candidate.Path, slot)) continue;
                    menu.menu.AppendAction("重新绑定 " + candidate.Label, _ => RebindSlot(slot, candidate));
                }
            }

            if (group != null)
                menu.menu.AppendAction("移出分组",
                    _ => EditLayout("移出表单字段", () => group.fields.Remove(slot)));

            if (menu.menu.MenuItems().Count > 0) row.Add(menu);
            if (displayEditor != null)
            {
                var stack=new VisualElement();
                stack.Add(row);stack.Add(displayEditor);
                return stack;
            }
            return row;
        }

    }
}
