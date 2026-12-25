using System;
using UnityEditor;
using UnityEngine;
using ZeroEngine.Inspector;

namespace ZeroEngine.Inspector.Samples
{
    // A local menu is the only way this example exposes its one reviewed field.
    internal static class StudioLightReview
    {
        private const string RegisterMenu = "Tools/ZeroEngine/Inspector/Studio Light/登记选中灯光的强度";
        private const string RevokeMenu = "Tools/ZeroEngine/Inspector/Studio Light/移除本次登记";
        private const string DraftMenu = "Tools/ZeroEngine/Inspector/Studio Light/试填一份强度草稿";
        private static IDisposable registration;
        private static ScriptableObject registered;


        [MenuItem(RegisterMenu, true)]
        private static bool CanRegister() => Available() && !InspectorReview.HasPendingProposal;

        private static bool Available()
        {
            if (!(Selection.activeObject is ScriptableObject asset) || !InspectorWorkbench.Enabled) return false;
            var script = MonoScript.FromScriptableObject(asset);
            return script && AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(script)) ==
                "c8f0efb27aa45809983d3de5639b4293" && AssetDatabase.IsMainAsset(asset);
        }

        [MenuItem(RegisterMenu)]
        private static void Register()
        {
            if (!CanRegister()) return;
            Revoke();
            var selected = (ScriptableObject)Selection.activeObject;
            registration = InspectorReview.Register(selected, "studio", selected.name, "intensity",
                InspectorFieldOrigin.Authored, "Studio Light · 原始配置");
            registered = selected;
            Debug.Log("已登记 studio / intensity。请选择试填一份强度草稿，或通过可选的 ze.inspector resolve 查询。", selected);
        }

        [MenuItem(DraftMenu, true)]
        private static bool CanDraft() => Available() && registered && registered == Selection.activeObject &&
                                          registration != null && !InspectorReview.HasPendingProposal;

        [MenuItem(DraftMenu)]
        private static void Draft()
        {
            if (!CanDraft()) return;
            try
            {
                var targets = InspectorReview.Resolve("studio");
                if (targets.Length != 1 || targets[0].field != "intensity" ||
                    !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(registered, out string guid, out long localId) ||
                    targets[0].assetGuid != guid || targets[0].localId != localId)
                    throw new InvalidOperationException("存在同名配置或资产已变化。请核对登记。");

                var item = targets[0];
                InspectorReview.Draft(item.fingerprint, item.current, item.current == "0.85" ? "0.72" : "0.85");
                InspectorWorkbench.OpenReview();
            }
            catch (Exception error)
            {
                Debug.LogWarning(error.Message, registered);
            }
        }

        [MenuItem(RevokeMenu, true)]
        private static bool CanRevoke() => registration != null;

        [MenuItem(RevokeMenu)]
        private static void Revoke()
        {
            registration?.Dispose();
            registration = null;
            registered = null;
        }
    }
}
