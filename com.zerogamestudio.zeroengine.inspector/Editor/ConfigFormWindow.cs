using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using ZeroEngine.EditorUI.Toolkit;
using ZeroEngine.Preview;
using UnityEngine.Serialization;
using Object = UnityEngine.Object;
using static ZeroEngine.Inspector.InspectorFieldView;

namespace ZeroEngine.Inspector
{
    internal sealed partial class ConfigFormWindow : EditorWindow
    {
        internal const string StylePath =
            "Packages/com.zerogamestudio.zeroengine.inspector/Editor/ConfigFormWindow.uss";
        private static StyleSheet cachedStyle;
        private static bool styleResolved;
        private static bool loggedMissingStyle;
        private const HideFlags DraftFlags = HideFlags.HideInHierarchy | HideFlags.DontSave;

        static ConfigFormWindow()
        {
            EditorApplication.projectChanged += InvalidateStyleCache;
        }

        internal static void InvalidateStyleCache()
        {
            cachedStyle = null;
            styleResolved = false;
            loggedMissingStyle = false;
        }

        /// <summary>Loads the Inspector workbench stylesheet from UPM or co-located Assets/ fallback.</summary>
        internal static StyleSheet LoadStyleSheet()
        {
            if (styleResolved) return cachedStyle;
            styleResolved = true;

            cachedStyle = AssetDatabase.LoadAssetAtPath<StyleSheet>(StylePath);
            if (cachedStyle != null) return cachedStyle;

            string[] guids = AssetDatabase.FindAssets("ConfigFormWindow t:StyleSheet");
            string resolvedPath = null;
            int colocatedMatches = 0;

            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                if (string.IsNullOrEmpty(path)) continue;
                if (!string.Equals(Path.GetFileNameWithoutExtension(path), "ConfigFormWindow", StringComparison.Ordinal))
                    continue;

                // Require sibling ConfigFormWindow.cs so another plugin's stylesheet is never loaded by name collision.
                string siblingScript = Path.ChangeExtension(path, ".cs");
                if (AssetDatabase.LoadAssetAtPath<MonoScript>(siblingScript) == null)
                    continue;

                colocatedMatches++;
                if (cachedStyle == null)
                {
                    resolvedPath = path;
                    cachedStyle = AssetDatabase.LoadAssetAtPath<StyleSheet>(path);
                }
            }

            if (colocatedMatches > 1)
                Debug.LogWarning($"[ZeroEngine.Inspector] Multiple co-located ConfigFormWindow.uss assets found ({colocatedMatches}); using '{resolvedPath}'.");

            if (cachedStyle == null && !loggedMissingStyle)
            {
                loggedMissingStyle = true;
                Debug.LogWarning("[ZeroEngine.Inspector] ConfigFormWindow.uss could not be resolved next to ConfigFormWindow.cs.");
            }
            return cachedStyle;
        }

        [SerializeField] private InspectorWorkbenchSession session = new();
        [SerializeField, FormerlySerializedAs("samples")] private ScriptableObject[] legacySamples;
        [SerializeField, FormerlySerializedAs("sampleIndex")] private int legacyIndex = 0;
        [SerializeField, FormerlySerializedAs("valueSession")] private ConfigFormValueDraft legacyDraft;
        private SerializedObject values => session.Data;
        private ConfigFormValueDraft valueSession => session.Draft;
        [SerializeField] private ConfigFormLayout draft;
        [SerializeField] private ConfigFormLayout saved;
        [SerializeField] private string savedGuid, savedJson, savedFileStamp, draftBaseline;
        private List<ConfigFormValueDraft.Change> reviewed;
        private List<ConfigFormValueDraft.Change> closeReview;
        private string lastSave;
        private string notice;
        private string layoutQuery = "";
        [SerializeField] private string valueQuery = "";
        [SerializeField] private string editingDisplay;
        [SerializeField] private bool changedOnly;
        private int layoutRevision;
        [SerializeField] private FormView formView = FormView.Values;

        private enum FormView
        {
            Split,
            Layout,
            Values
        }

        private const int SplitWidth = 680;
        private bool narrow;
        private FormView DisplayedView => narrow && formView == FormView.Split ? FormView.Layout : formView;

        private bool DraftChanged => draft && Stamp(draft) != draftBaseline;
        private bool ValuesChanged => valueSession?.CountChanges() > 0;
        private bool SamplesAvailable => session.IsAvailable;
        internal bool IsEditing(Object asset) => asset && session.Current == asset;

        internal void ShowMode(bool arrange)
        {
            formView = arrange || session.IsComponent ? FormView.Split : FormView.Values;
            reviewed = null;
            Refresh();
        }

        public void CreateGUI()
        {
            var root = rootVisualElement;
            ZeTheme.Attach(root);
            root.AddToClassList("cfg-form");
            ConfigFormPalette.Apply(root);
            root.UnregisterCallback<GeometryChangedEvent>(OnWindowSize);
            root.RegisterCallback<GeometryChangedEvent>(OnWindowSize);
            root.UnregisterCallback<KeyDownEvent>(OnKeyDownShortcut, TrickleDown.TrickleDown);
            root.RegisterCallback<KeyDownEvent>(OnKeyDownShortcut, TrickleDown.TrickleDown);
            SetWidth(root.layout.width);

            var style = LoadStyleSheet();
            if (style && !root.styleSheets.Contains(style)) root.styleSheets.Add(style);
            Refresh();
        }

        internal static bool IsPrimaryShortcut(KeyDownEvent evt)
        {
            bool primary = Application.platform == RuntimePlatform.OSXEditor
                ? evt.commandKey && !evt.ctrlKey
                : evt.ctrlKey && !evt.commandKey;
            return primary && !evt.shiftKey && !evt.altKey;
        }

        private static VisualElement FindAncestorWithClass(VisualElement element, string className)
        {
            for (var cursor = element; cursor != null; cursor = cursor.parent)
                if (cursor.ClassListContains(className)) return cursor;
            return null;
        }

        private void OnKeyDownShortcut(KeyDownEvent evt)
        {
            if (evt.keyCode == KeyCode.F && IsPrimaryShortcut(evt))
            {
                var focused = rootVisualElement.focusController?.focusedElement as VisualElement;
                var activePane = FindAncestorWithClass(focused, "cfg-layout")
                    ?? FindAncestorWithClass(focused, "cfg-values");
                var search = activePane?.Q<ToolbarSearchField>("layout-search")
                    ?? activePane?.Q<ToolbarSearchField>("value-search")
                    ?? rootVisualElement.Q<ToolbarSearchField>("value-search")
                    ?? rootVisualElement.Q<ToolbarSearchField>("layout-search");
                if (search == null) return;
                search.Focus();
                search.Q<TextField>()?.Focus();
                evt.StopPropagation();
                return;
            }

            if (evt.keyCode == KeyCode.S && IsPrimaryShortcut(evt))
            {
                if (!ConfigFormPreview.IsActive || !draft || !SamplesAvailable || reviewed != null || activeGrip != null) return;
                var resolution = Resolve();
                if (ValuesChanged)
                {
                    if (CanWrite(resolution)) ReviewValues();
                    else
                    {
                        notice = ConfigFormWriteGuard.Find(session.Current)
                            ?? "当前存在写入保护或模板问题，请先解决后再审查并保存数值草稿。";
                        Refresh();
                    }
                    evt.StopPropagation();
                }
                else if (DraftChanged && CanSaveLayout(resolution))
                {
                    SaveTemplate();
                    evt.StopPropagation();
                }
                return;
            }

            if (evt.keyCode == KeyCode.Escape && activeGrip == null)
            {
                if (reviewed != null)
                {
                    reviewed = null;
                    Refresh();
                    evt.StopPropagation();
                    return;
                }

                var focused = rootVisualElement.focusController?.focusedElement as VisualElement;
                var activeSearch = focused?.GetFirstAncestorOfType<ToolbarSearchField>();
                if (activeSearch != null && !string.IsNullOrEmpty(activeSearch.value))
                {
                    activeSearch.value = string.Empty;
                    evt.StopPropagation();
                }
            }
        }

        private void SetWidth(float width)
        {
            if (float.IsNaN(width) || width <= 0) return;
            narrow = width < SplitWidth;
            rootVisualElement.EnableInClassList("cfg-narrow", narrow);
        }

        private void OnWindowSize(GeometryChangedEvent e)
        {
            bool wasNarrow = narrow;
            SetWidth(e.newRect.width);
            if (wasNarrow == narrow) return;
            // Keep the selected tab, draft, filter and review. Recompose the two panes
            // only when the selected split view no longer fits the actual dock.
            if (formView == FormView.Split && reviewed == null)
                rootVisualElement.schedule.Execute(() => { if (this && session != null) Refresh(); });
        }

        private void OnEnable()
        {
            session ??= new InspectorWorkbenchSession();
            session.Adopt(legacySamples, legacyIndex, legacyDraft);
            legacySamples = null;
            legacyDraft = null;
            Undo.undoRedoEvent += OnUndoRedo;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
            EditorApplication.projectChanged += OnProjectChanged;
            PreviewRuntime.Feature(ConfigFormPreview.Id).Changed += OnGateChanged;
        }

        private void OnDisable()
        {
            ClearDragTargets();
            Undo.undoRedoEvent -= OnUndoRedo;
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            EditorApplication.projectChanged -= OnProjectChanged;
            PreviewRuntime.Feature(ConfigFormPreview.Id).Changed -= OnGateChanged;
            rootVisualElement.Unbind();
            session.Unbind();
        }

        private void OnDestroy()
        {
            session.Dispose();
            if (draft)
            {
                Undo.ClearUndo(draft);
                DestroyImmediate(draft);
            }
        }

        private void OnPlayModeChanged(PlayModeStateChange _) => Refresh();
        private void OnGateChanged(bool _) => Refresh();

        private void OnProjectChanged()
        {
            if (draft && ConfigFormPreview.IsActive && (!SamplesAvailable || reviewed != null)) Refresh();
        }

        private void OnUndoRedo(in UndoRedoInfo info)
        {
            layoutRevision++;
            string undoName = info.undoName;
            if (!draft || !SamplesAvailable)
            {
                Refresh();
                return;
            }

            TryRun(() =>
            {
                bool combined = undoName == ConfigFormPreview.SaveValuesAndTemplateUndo;
                if (!session.IsComponent && (combined || undoName == ConfigFormPreview.SaveValuesUndo || undoName == ConfigFormChangeReview.UndoLabel) && !ValuesChanged)
                    UpdateDraftAfterValueUndo();

                if (!DraftChanged &&
                    (combined || undoName == InspectorLayoutStore.SaveTemplateUndo || undoName == InspectorLayoutStore.CreateTemplateUndo))
                {
                    var current = InspectorLayoutStore.Load(session.Current);
                    if (InspectorLayoutStore.TemplateIdentity(current) != savedGuid || Stamp(current) != savedJson)
                        ReloadTemplate();
                }
            });
        }

        private void UpdateDraftAfterValueUndo()
        {
            SelectSample(session.Index);
        }

        internal void OpenSample(Object source)
        {
            TryRun(() =>
            {
                if (!InspectorTargets.CanArrange(source))
                    throw new InvalidOperationException("请选择项目配置资产或项目脚本组件。");
                if (!ConfigFormPreview.IsActive) ConfigFormPreview.Activate();
                if (DraftChanged || ValuesChanged)
                {
                    if (IsEditing(source)) return;
                    throw new InvalidOperationException("当前对象还有草稿。请保存或放弃后再切换。");
                }

                var previous = session.Current;
                rootVisualElement.Unbind();
                session.Open(source);
                ResetValueView();
                if (!draft || !previous || previous.GetType() != source.GetType()) ReloadTemplate();
            });
        }

        private void SelectSample(int index)
        {
            rootVisualElement.Unbind();
            session.Select(index);
            ResetValueView();
        }

        private void ResetValueView()
        {
            reviewed = null;
            closeReview = null;
            valueQuery = "";
            changedOnly = false;
            editingDisplay = null;
            lastSave = null;
        }

        private void ReloadTemplate()
        {
            var template = InspectorLayoutStore.Load(session.Current);
            if (template && !EditorUtility.IsDirty(template))
                ConfigFormAssetWrite.SyncExternalFile(template, InspectorLayoutStore.TemplateIdentity(template) == savedGuid ? savedFileStamp : null);
            layoutRevision++;
            if (!draft)
            {
                draft = CreateInstance<ConfigFormLayout>();
                draft.hideFlags = DraftFlags;
            }

            Undo.ClearUndo(draft);
            if (template)
            {
                draft.CopyFrom(template);
            }
            else
            {
                draft.version = ConfigFormLayout.CurrentVersion;
                draft.targetScript = InspectorTargets.Script(session.Current);
                ConfigFormSuggestedLayout.Fill(draft, values);
            }

            MarkTemplateSaved(template);
        }

        private void SaveTemplate() => TryRun(SaveTemplateCore);

        private InspectorLayoutStore.TemplateWrite PrepareTemplateCore()
        {
            if (!CanSaveLayout(Resolve()))
                throw new InvalidOperationException("请先修复模板中失效的字段。");
            return InspectorLayoutStore.PrepareTemplate(draft, savedGuid, savedJson, savedFileStamp);
        }

        private void SaveTemplateCore() => MarkTemplateSaved(InspectorLayoutStore.SavePreparedTemplate(PrepareTemplateCore()));

        private void MarkTemplateSaved(ConfigFormLayout template)
        {
            saved = template;
            savedGuid = InspectorLayoutStore.TemplateIdentity(saved);
            savedJson = Stamp(saved);
            savedFileStamp = saved ? ConfigFormAssetWrite.FileStamp(saved) : null;
            draftBaseline = Stamp(draft);
        }

        private void ReviewValues()
        {
            TryRun(() =>
            {
                if (!CanWrite(Resolve())) throw new InvalidOperationException("请先修复模板并确认配置仍可编辑。");
                reviewed = valueSession.ReviewForConfirmation(draft);
            });
        }

        private void ConfirmValues()
        {
            if (!CanWrite(Resolve())) throw new InvalidOperationException("配置或布局已变化，请重新核对。");
            int count;
            try { count = valueSession.Save(draft, reviewed); }
            catch (InvalidOperationException)
            {
                if (valueSession.Available) reviewed = valueSession.Review(draft);
                throw;
            }
            SelectSample(session.Index);
            lastSave = $"已保存 {count} 项";
        }

        public override void SaveChanges()
        {
            try
            {
                if (ValuesChanged)
                {
                    reviewed ??= closeReview;
                    if (reviewed == null) throw new InvalidOperationException("请先回到工作台审查这些字段，再保存草稿。");
                    if (DraftChanged)
                    {
                        var layout = PrepareTemplateCore();
                        int count = valueSession.SaveWithTemplate(draft, reviewed, layout);
                        MarkTemplateSaved(layout.Result);
                        SelectSample(session.Index);
                        lastSave = $"已保存布局及 {count} 项数值";
                    }
                    else ConfirmValues();
                }
                else if (DraftChanged) SaveTemplateCore();
                base.SaveChanges();
            }
            catch (Exception error)
            {
                notice = error.Message;
                Refresh();
                throw;
            }
        }

        public override void DiscardChanges()
        {
            if (SamplesAvailable)
            {
                SelectSample(session.Index);
                ReloadTemplate();
            }
            else
            {
                // Closing or explicitly discarding during a gate/play transition must also release a paused draft.
                rootVisualElement.Unbind();
                session.Dispose();
                if (draft)
                {
                    Undo.ClearUndo(draft);
                    DestroyImmediate(draft);
                    draft = null;
                }
                saved = null;
                savedGuid = savedJson = savedFileStamp = draftBaseline = null;
            }
            reviewed = null;
            closeReview = null;
            base.DiscardChanges();
            Refresh();
        }

        private static string Stamp(UnityEngine.Object asset) =>
            asset ? EditorJsonUtility.ToJson(asset) : null;

        private ConfigFormResolution Resolve() =>
            ConfigFormLayoutResolver.Resolve(ConfigFormLayout.ReadFields(values), draft.groups);

        private bool IsCompatible =>
            draft && draft.version == ConfigFormLayout.CurrentVersion && draft.targetScript &&
            session.Current && draft.targetScript.GetClass() == session.Current.GetType();

        private bool CanSaveLayout(ConfigFormResolution resolution) => IsCompatible && resolution.CanEdit && session.IsAvailable;

        private bool CanWrite(ConfigFormResolution resolution) => CanSaveLayout(resolution) &&
            valueSession != null && ConfigFormWriteGuard.Find(session.Current) == null;

        private void Refresh()
        {
            ClearDragTargets();
            var root = rootVisualElement;
            root.Unbind();
            root.Clear();

            var blocked = ConfigFormWriteGuard.IsRecovery(notice) ? notice :
                ConfigFormWriteGuard.Find(session.Current) ?? ConfigFormWriteGuard.Find(saved);
            if (blocked != null)
                root.Add(ConfigFormWriteGuard.Notice(blocked));
            else if (!string.IsNullOrEmpty(notice))
                root.Add(new ZeNoticeBanner(notice, tone: ZeTone.Warning));

            if (!ConfigFormPreview.IsActive || !draft || !SamplesAvailable || values == null)
            {
                var landing = new VisualElement();
                landing.AddToClassList("cfg-landing");
                string reason = EditorApplication.isPlayingOrWillChangePlaymode ? "播放期间已暂停调参，退出播放后可继续。"
                    : !ConfigFormPreview.IsActive && draft ? "共享 Inspector 已关闭，当前草稿仍保留在窗口中。"
                    : draft && !SamplesAvailable ? "配置正在导入或已移除，请在 Project 中重新选择。"
                    : "选择配置资产或组件，打开类型布局。";
                bool discardsDraft = (ValuesChanged || DraftChanged) && session.Targets.Length != 0 &&
                    !InspectorTargets.CanArrange(session.Current);
                var empty = new ZeEmptyState(
                    "配置工作台",
                    reason,
                    ZeIconType.Sliders,
                    discardsDraft ? "放弃草稿并打开当前选择" : "打开当前选择",
                    () =>
                    {
                        InspectorTargets.Choose(Selection.activeObject, selected =>
                        {
                            if (discardsDraft && InspectorTargets.CanArrange(selected)) DiscardChanges();
                            OpenSample(selected);
                        });
                    });
                var start = empty.Q<Button>();
                if (start != null)
                {
                    start.name = "start-preview";
                    start.AddToClassList("cfg-action");
                    start.AddToClassList("cfg-primary");
                    start.SetEnabled(!EditorApplication.isPlayingOrWillChangePlaymode);
                }
                landing.Add(empty);
                root.Add(landing);
                UpdateDraftStatus();
                return;
            }

            var resolution = Resolve();
            root.Add(BuildToolbar());
            if (reviewed != null)
            {
                root.Add(ConfigFormDraftReviewView.Build(valueSession, reviewed,
                    () => { reviewed = null; Refresh(); }, ReviewValues, () => TryRun(ConfirmValues),
                    change => UpdateReviewedField(change, true), change => UpdateReviewedField(change, false)));
                if (blocked != null) root.Q<Button>("draft-confirm")?.SetEnabled(false);
                UpdateDraftStatus();
                return;
            }

            var columns = new VisualElement();
            columns.AddToClassList("cfg-columns");
            columns.EnableInClassList("cfg-columns--open", DisplayedView != FormView.Split);
            root.Add(columns);
            if (DisplayedView != FormView.Values)
                columns.Add(BuildLayoutPane(resolution, DisplayedView == FormView.Layout));
            if (DisplayedView != FormView.Layout)
            {
                var valuePane = BuildValuePane(resolution, DisplayedView == FormView.Values);
                columns.Add(valuePane);
                valuePane.Bind(values);
            }
            UpdateDraftStatus();
        }

        private VisualElement BuildToolbar()
        {
            var toolbar = new VisualElement();
            toolbar.AddToClassList("cfg-toolbar");
            var document = new VisualElement();
            document.AddToClassList("cfg-document");
            toolbar.Add(document);
            var assets = session.Assets;
            if (session.IsComponent)
            {
                var title = new Label(session.Current.GetType().Name) { tooltip = session.Current.name };
                title.AddToClassList("cfg-asset-title");
                document.Add(title);
            }
            else
            {
                var current = (ScriptableObject)session.Current;
                AddSampleArtwork(document);
                if (document.childCount == 0)
                {
                    var badge = new VisualElement();
                    badge.AddToClassList("cfg-doc-icon");
                    badge.Add(new ZeIcon(ZeIconType.Sliders, 16f));
                    document.Add(badge);
                }
                var labels = new InspectorSampleLabels(assets);
                if (assets.Length > 1)
                {
                    var selector = new PopupField<ScriptableObject>(new List<ScriptableObject>(assets), session.Index, labels.Name, labels.Name)
                    {
                        name = "sample-selector", tooltip = AssetDatabase.GetAssetPath(current)
                    };
                    selector.AddToClassList("cfg-selector");
                    selector.RegisterValueChangedCallback(change => TryRun(() =>
                    {
                        if (ValuesChanged) throw new InvalidOperationException("当前副本有数值草稿。请先保存或重新加载数值。");
                        int index = Array.IndexOf(assets, change.newValue);
                        if (index >= 0) SelectSample(index);
                    }));
                    document.Add(selector);
                }
                else
                {
                    var title = new Label(labels.Name(current)) { tooltip = AssetDatabase.GetAssetPath(current) };
                    title.AddToClassList("cfg-asset-title");
                    document.Add(title);
                }

                var typeTag = new Label(current.GetType().Name) { tooltip = current.GetType().FullName };
                typeTag.AddToClassList("cfg-asset-type");
                document.Add(typeTag);
            }

            var tabs = new Toolbar();
            tabs.AddToClassList("cfg-view-tabs");
            if (!session.IsComponent) tabs.Add(ViewToggle("调参", "view-values", FormView.Values));
            tabs.Add(ViewToggle("编排", "view-layout", FormView.Layout));
            tabs.Add(ViewToggle("并排", "view-split", FormView.Split));
            toolbar.Add(tabs);

            tabs.tooltip = "窄窗口显示单栏，宽度达到 680 像素后可并排编排和预览。";
            if (session.IsComponent)
            {
                var context = new Label("组件类型布局") { tooltip = "布局保存到脚本类型。实例数值在 Inspector 中编辑。" };
                context.AddToClassList("cfg-layout-status");
                toolbar.Add(context);
                toolbar.Add(ActionButton("在 Inspector 中查看", () => Selection.activeObject =
                    session.Current is MonoBehaviour component ? component.gameObject : session.Current,
                    "open-native-inspector"));
                return toolbar;
            }
            if (DisplayedView == FormView.Layout)
            {
                var valueStatus = new Label { name = "value-draft-status" };
                valueStatus.AddToClassList("cfg-value-status");
                valueStatus.TrackSerializedObjectValue(values, _ => UpdateDraftStatus());
                toolbar.Add(valueStatus);
            }
            Button review = ConfigFormChangeReview.CanCompare(assets)
                ? ActionButton("批量对照", () => ConfigFormChangeWindow.Open(assets), "review-samples")
                : null;
            if (review != null) toolbar.Add(review);
            toolbar.Add(ActionButton("在 Inspector 中查看", () => Selection.activeObject =
                session.Current is MonoBehaviour component ? component.gameObject : session.Current,
                "open-native-inspector"));
            return toolbar;
        }

        private void AddSampleArtwork(VisualElement toolbar)
        {
            if (!draft || draft.groups == null) return;
            foreach (var group in draft.groups)
            {
                if (group?.fields == null) continue;
                foreach (var slot in group.fields)
                {
                    if (slot == null || !slot.pinned || string.IsNullOrEmpty(slot.path)) continue;
                    using var property = values.FindProperty(slot.path);
                    if (property == null || property.propertyType != SerializedPropertyType.ObjectReference) continue;
                    var art = property.objectReferenceValue;
                    if (art is not Sprite && art is not Texture2D) continue;
                    var image = new Image { name = "sample-artwork", scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore };
                    if (art is Sprite sprite) image.sprite = sprite;
                    else image.image = (Texture2D)art;
                    image.AddToClassList("cfg-sample-artwork");
                    toolbar.Add(image);
                    return;
                }
            }
        }

        private void UpdateDraftStatus()
        {
            int count = valueSession?.CountChanges() ?? 0;
            bool dirtyLayout = DraftChanged;
            hasUnsavedChanges = count != 0 || dirtyLayout;
            closeReview = count != 0 && SamplesAvailable ? valueSession.Review(draft) : null;
            var message = closeReview == null ? "" : string.Join("\n", closeReview.Take(6)
                .Select(change => $"{change.Label}   {change.Before} → {change.After}"));
            if (count > 6) message += $"\n另有 {count - 6} 项改动";
            if (dirtyLayout) message += "\n共享布局也有修改";
            var selected = session.Current;
            saveChangesMessage = $"{(selected ? selected.name : "配置")} 有未保存的草稿。\n{message.Trim()}\n保存将写入项目，取消可展开核对。";
            var root = rootVisualElement;
            var changeFilter = root.Q<ToolbarToggle>("only-changed");
            changeFilter?.SetEnabled(count > 0 || changedOnly);
            root.Q<ConfigFormDraftFieldList>()?.ShowChanges(closeReview, changedOnly);
            var status = root.Q<Label>("value-draft-status");
            if (status != null)
            {
                status.text = count != 0 ? $"• {count} 项已修改" : lastSave ?? "无未保存改动";
                status.EnableInClassList("cfg-dirty", count != 0);
                status.style.display = DisplayStyle.Flex;
            }
            var button = root.Q<Button>("draft-review");
            if (button != null) button.SetEnabled(count != 0 && SamplesAvailable && CanWrite(Resolve()));
            var compare = root.Q<Button>("review-samples");
            if (compare != null)
            {
                compare.SetEnabled(count == 0);
                compare.tooltip = count == 0 ? "比较选中资产的已保存值" : "先审查本次草稿，再比较多个资产";
            }
        }

        private ToolbarToggle ViewToggle(string text, string name, FormView view)
        {
            var toggle = new ToolbarToggle { name = name, text = text, value = DisplayedView == view };
            toggle.AddToClassList("cfg-view-toggle");
            if (view == FormView.Split) toggle.AddToClassList("cfg-split-choice");
            toggle.EnableInClassList("cfg-view-current", DisplayedView == view);
            toggle.RegisterValueChangedCallback(change =>
            {
                if (!change.newValue)
                {
                    toggle.SetValueWithoutNotify(DisplayedView == view);
                    return;
                }

                reviewed = null;
                formView = view;
                Refresh();
            });
            return toggle;
        }

        private VisualElement TemplateFooter(ConfigFormResolution resolution)
        {
            var footer = PaneFooter();
            bool hasSavedLayout = saved && !DraftChanged;
            var status = new Label(hasSavedLayout ? "模板已保存" : !saved && !DraftChanged ? "建议布局" : "模板草稿");
            status.AddToClassList("cfg-layout-status");
            status.EnableInClassList("cfg-status-saved", hasSavedLayout);
            footer.Add(status);
            footer.Add(ActionButton("重载模板", () => TryRun(ReloadTemplate), "reload-template",
                "放弃布局草稿，重新读取已保存的模板"));

            var save = ActionButton("保存模板", SaveTemplate, "save-template", variant: ZeButtonVariant.Primary);
            save.AddToClassList("cfg-primary");
            save.SetEnabled(IsCompatible && resolution.CanEdit && !hasSavedLayout);
            footer.Add(save);
            return footer;
        }

        private VisualElement ValuesFooter(bool writable)
        {
            var footer = PaneFooter();
            var valueStatus = new Label { name = "value-draft-status" };
            valueStatus.AddToClassList("cfg-value-status");
            valueStatus.AddToClassList("cfg-footer-status");
            valueStatus.TrackSerializedObjectValue(values, _ => UpdateDraftStatus());
            footer.Add(valueStatus);

            footer.Add(ActionButton("重载数值", () => TryRun(() => SelectSample(session.Index)), "reload-values",
                "放弃数值草稿，重新读取配置资产"));
            var save = ActionButton("审查本次草稿", ReviewValues, "draft-review", "核对这次修改的原值和草稿值", ZeButtonVariant.Primary);
            save.AddToClassList("cfg-primary");
            save.SetEnabled(writable);
            footer.Add(save);
            return footer;
        }

        private void UpdateReviewedField(ConfigFormValueDraft.Change change, bool adoptSource) => TryRun(() =>
        {
            if (adoptSource) valueSession.AcceptSource(change);
            else valueSession.RevertDraft(change);
            reviewed = valueSession.ReviewForConfirmation(draft);
            if (reviewed.Count == 0) reviewed = null;
        });

        private VisualElement BuildValuePane(ConfigFormResolution resolution, bool fullWidth)
        {
            var pane = new VisualElement();
            pane.AddToClassList("cfg-pane");
            pane.AddToClassList("cfg-values");
            pane.EnableInClassList("cfg-pane--open", fullWidth);

            if (!fullWidth)
            {
                var header = PaneHeader("数值预览");
                pane.Add(header);
            }

            var searchBar = new VisualElement();
            searchBar.AddToClassList("cfg-value-filters");
            searchBar.EnableInClassList("cfg-value-filters-full", fullWidth);
            var filter = new ToolbarSearchField { name = "value-search", tooltip = "按字段名、序列化路径或分组筛选" };
            filter.AddToClassList("cfg-value-search");
            filter.SetValueWithoutNotify(valueQuery);
            searchBar.Add(filter);
            var onlyChanged = new ToolbarToggle { name = "only-changed", text = "只看已改", tooltip = "只显示这份草稿中有改动的字段" };
            onlyChanged.SetValueWithoutNotify(changedOnly);
            if (!session.IsComponent) searchBar.Add(onlyChanged);
            pane.Add(searchBar);

            var scroll = new ScrollView { name = "value-fields" };
            scroll.AddToClassList("cfg-value-scroll");
            scroll.EnableInClassList("cfg-value-focus", fullWidth);
            pane.Add(scroll);

            if (!IsCompatible)
            {
                scroll.Add(new ZeNoticeBanner("模板版本或类型不匹配，已暂停数值编辑。", tone: ZeTone.Warning));
                if (draft.version == ConfigFormLayout.CurrentVersion && !draft.targetScript)
                {
                    scroll.Add(ZeTheme.CreateButton("重新关联配置类型", () => TryRun(() =>
                    {
                        Undo.RecordObject(draft, "恢复表单类型绑定");
                        draft.targetScript = InspectorTargets.Script(session.Current);
                    }), ZeButtonVariant.Tonal));
                }
            }

            if (!resolution.CanEdit)
            {
                var warning = new ZeNoticeBanner("修复模板字段后可编辑数值。", string.Join("\n", resolution.Issues),
                    ZeTone.Warning);
                warning.AddToClassList("cfg-field-alert");
                scroll.Add(warning);
            }

            bool writable = CanWrite(resolution);
            var overview = InspectorAssetOverview.Element(values,session.Current,draft);
            void ShowOverview(bool visible) => overview.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
            ShowOverview(string.IsNullOrWhiteSpace(valueQuery) && !changedOnly);
            scroll.Add(overview);
            filter.RegisterValueChangedCallback(e => ShowOverview(string.IsNullOrWhiteSpace(e.newValue) && !changedOnly));
            onlyChanged.RegisterValueChangedCallback(e => ShowOverview(string.IsNullOrWhiteSpace(valueQuery) && !e.newValue));
            var fields = new ConfigFormDraftFieldList();
            scroll.Add(fields);
            AppendValueFields(fields, values, draft.groups, resolution, writable);
            fields.IndexRows(draft.groups, resolution);
            fields.SetQuery(valueQuery);
            filter.RegisterValueChangedCallback(change =>
            {
                valueQuery = change.newValue;
                fields.SetQuery(valueQuery);
                fields.ShowChanges(closeReview, changedOnly);
                scroll.scrollOffset = Vector2.zero;
            });
            onlyChanged.RegisterValueChangedCallback(change =>
            {
                changedOnly = change.newValue;
                fields.ShowChanges(closeReview, changedOnly);
                scroll.scrollOffset = Vector2.zero;
            });
            if (session.IsComponent)
            {
                var footer = PaneFooter();
                footer.Add(new Label("实例数值在 Inspector 中编辑"));
                pane.Add(footer);
            }
            else pane.Add(ValuesFooter(writable));
            return pane;
        }

        private static VisualElement PaneHeader(string title)
        {
            var header = new VisualElement();
            header.AddToClassList("cfg-pane-header");
            var label = new Label(title);
            label.AddToClassList("cfg-pane-title");
            header.Add(label);
            return header;
        }

        private static VisualElement PaneFooter()
        {
            var footer = new VisualElement();
            footer.AddToClassList("cfg-pane-footer");
            return footer;
        }

        private static Button ActionButton(string text, Action action, string name = "", string tooltip = "",
            ZeButtonVariant variant = ZeButtonVariant.Secondary)
        {
            var button = ZeTheme.CreateButton(text, action, variant, small: true, tooltip: tooltip);
            button.name = name;
            button.AddToClassList("cfg-action");
            return button;
        }

        private static VisualElement DropArea(string text)
        {
            var area = new Label(text);
            area.AddToClassList("cfg-drop");
            return area;
        }

        private void AddDropTarget(VisualElement element, ConfigFormGroup destination, int index, string before = null)
            => dropTargets[element] = (destination, index, before);

        private bool IsCurrentDrag(FieldDrag item) =>
            item != null && item.Owner == this && item.LayoutRevision == layoutRevision;

        private void MoveField(FieldDrag item, ConfigFormGroup destination, int index)
        {
            if (!IsCurrentDrag(item) || !draft || (destination != null && !draft.groups.Contains(destination))) return;

            if (item.Group != null && !draft.groups.Contains(item.Group)) return;
            if (!TryGetDropIndex(item.Group, item.Slot, destination, index, out int insertion)) return;
            if (item.Group == null && (PathUsedElsewhere(item.Field.Path) ||
                !Resolve().Unassigned.Any(field => field.Path == item.Field.Path))) return;

            EditLayout("移动表单字段", () =>
            {
                item.Group?.fields.Remove(item.Slot);
                if (destination == null) return;

                destination.fields ??= new List<ConfigFormSlot>();
                var slot = item.Slot ?? new ConfigFormSlot();
                if (item.Slot == null) slot.Bind(item.Field);
                destination.fields.Insert(insertion, slot);
            }, item.Field.Path);
        }

        private void RebindSlot(ConfigFormSlot slot, ConfigFormField candidate)
        {
            if (slot.signature != candidate.Signature || PathUsedElsewhere(candidate.Path, slot) ||
                !Resolve().Unassigned.Any(field => field.Path == candidate.Path)) return;

            EditLayout("重新绑定表单字段", () => slot.Bind(candidate));
        }

        private bool PathUsedElsewhere(string path, ConfigFormSlot except = null) =>
            draft.groups.Any(group => group?.fields != null &&
                group.fields.Any(slot => slot != null && slot != except && slot.path == path));

        private void MoveGroup(ConfigFormGroup group, int direction)
        {
            int index = draft.groups.IndexOf(group);
            int destination = index + direction;
            if (index < 0 || destination < 0 || destination >= draft.groups.Count) return;

            EditLayout("移动表单分组", () =>
            {
                draft.groups.RemoveAt(index);
                draft.groups.Insert(destination, group);
            });
        }

        private void EditLayout(string label, Action change, string revealField = null)
        {
            if (!ConfigFormPreview.IsActive || !IsCompatible) return;
            Undo.RecordObject(draft, label);
            change();
            int revision = ++layoutRevision;
            var owner = draft;
            UpdateDraftStatus();
            rootVisualElement.schedule.Execute(() =>
            {
                Refresh();
                if (revealField == null || formView != FormView.Split || revision != layoutRevision || owner != draft) return;
                var pane = rootVisualElement.Q<ScrollView>("value-fields");
                pane?.Q<ConfigFormDraftFieldList>()?.RevealMovedField(revealField, pane);
            });
        }

        private void TryRun(Action action)
        {
            notice = null;
            try
            {
                action();
            }
            catch (Exception error) when (error is InvalidOperationException or System.IO.IOException or UnauthorizedAccessException)
            {
                notice = error.Message;
            }

            Refresh();
        }

        private sealed class FieldDrag
        {
            internal readonly ConfigFormWindow Owner;
            internal readonly int LayoutRevision;
            internal readonly ConfigFormGroup Group;
            internal readonly ConfigFormSlot Slot;
            internal readonly ConfigFormField Field;

            internal FieldDrag(ConfigFormWindow owner, int layoutRevision,
                ConfigFormGroup group, ConfigFormSlot slot, ConfigFormField field)
            {
                Owner = owner;
                LayoutRevision = layoutRevision;
                Group = group;
                Slot = slot;
                Field = field;
            }
        }
    }
}
