using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace ZeroEngine.Inspector
{
    // An explicit ImportAsset can leave an already loaded NativeFormatImporter
    // object at its pre-save value. Keep that file out of all ZE commits until
    // a new Editor session, even if the user reopens the window or reloads C#.
    internal static class ConfigFormWriteGuard
    {
        internal const string Heading = "此文件的 ZE 写入已暂停";
        internal const string Guidance = "请另存其他改动，核对磁盘文件与副本后再重启 Unity。仅重新导入可能仍显示旧值。";

        private const string Prefix = Heading + "\n" + Guidance + "\n";

        private static string Key(string identity) =>
            "ZeroEngine.Inspector.Recovery." + Hash128.Compute(Application.dataPath + "|" + identity);

        internal static void Protect(string guid, string path, string details)
        {
            // Follow the original file across moves. A fresh GUID at its old
            // location must not inherit this pause. Fall back only for guidless files.
            string identity = string.IsNullOrEmpty(guid) ? path.ToUpperInvariant() : guid;
            SessionState.SetString(Key(identity), Prefix + details);
        }

        internal static string Find(Object asset)
        {
            if (!asset || !EditorUtility.IsPersistent(asset)) return null;
            string path = AssetDatabase.GetAssetPath(asset);
            if (string.IsNullOrEmpty(path)) return null;
            string guid = AssetDatabase.AssetPathToGUID(path);
            string value = string.IsNullOrEmpty(guid) ? "" : SessionState.GetString(Key(guid), "");
            if (value.Length == 0) value = SessionState.GetString(Key(path.ToUpperInvariant()), "");
            return value.Length == 0 ? null : value;
        }

        internal static void RequireWritable(Object asset)
        {
            string details = Find(asset);
            if (details != null) throw new InvalidOperationException(details);
        }

        internal static bool IsRecovery(string message) =>
            message != null && message.StartsWith(Prefix, StringComparison.Ordinal);

        internal static VisualElement Notice(string message)
        {
            var container = new VisualElement { name = "recovery-notice" };
            container.style.flexShrink = 0;

            var detail = new ScrollView(ScrollViewMode.Vertical) { name = "recovery-details" };
            detail.style.maxHeight = 174;
            detail.style.display = DisplayStyle.None;
            detail.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            var label = new Label(message.Substring(Prefix.Length)) { name = "recovery-diagnostic", enableRichText = false };
            label.AddToClassList("ze-text-caption");
            label.style.flexShrink = 0;
            label.style.marginBottom = 5;
            detail.Add(label);

            var banner = new ZeroEngine.EditorUI.Toolkit.ZeNoticeBanner(Heading, Guidance, ZeroEngine.EditorUI.Toolkit.ZeTone.Warning);
            container.Add(banner);

            var row = new VisualElement();
            row.AddToClassList("ze-row");
            row.AddToClassList("ze-row--wrap");
            row.AddToClassList("ze-row--gap");
            row.style.marginBottom = 6;

            var expand = ZeroEngine.EditorUI.Toolkit.ZeTheme.CreateButton("查看文件和原因", null, ZeroEngine.EditorUI.Toolkit.ZeButtonVariant.Secondary, small: true);
            expand.name = "recovery-expand";
            expand.clicked += () =>
            {
                bool show = detail.style.display.value == DisplayStyle.None;
                detail.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
                expand.text = show ? "收起详情" : "查看文件和原因";
            };
            var copy = ZeroEngine.EditorUI.Toolkit.ZeTheme.CreateButton("复制排查详情", null, ZeroEngine.EditorUI.Toolkit.ZeButtonVariant.Ghost, small: true, "包含本机文件路径，请核对后再分享。");
            copy.name = "recovery-copy";
            copy.clicked += () =>
            {
                EditorGUIUtility.systemCopyBuffer = message;
                copy.text = "已复制详情";
            };
            row.Add(expand);
            row.Add(copy);
            container.Add(row);
            container.Add(detail);
            return container;
        }
    }
}
