using System;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ZeroEngine.Inspector
{
    // Asset values live on a disposable working copy. Component layouts use a read-only live view:
    // opening a layout never instantiates a prefab, runs its lifecycle or creates an override.
    [Serializable]
    internal sealed class InspectorWorkbenchSession : IDisposable
    {
        [SerializeField] private Object[] targets = Array.Empty<Object>();
        [SerializeField] private int index;
        [SerializeField] private ConfigFormValueDraft valueDraft;
        [NonSerialized] private SerializedObject componentView;

        internal Object Current => index >= 0 && index < targets.Length ? targets[index] : null;
        internal Object[] Targets => targets;
        internal int Index => index;
        internal bool IsComponent => Current is MonoBehaviour;
        internal bool IsAvailable => ConfigFormPreview.IsActive && Current && targets.All(InspectorTargets.CanArrange);
        internal ConfigFormValueDraft Draft => valueDraft;
        internal SerializedObject Data => valueDraft?.Available == true ? valueDraft.Data :
            Current is MonoBehaviour component && component ? componentView ??= new SerializedObject(component) : null;
        internal ScriptableObject[] Assets => targets.OfType<ScriptableObject>().ToArray();

        internal void Adopt(ScriptableObject[] previous, int previousIndex, ConfigFormValueDraft previousDraft)
        {
            if (targets.Length != 0 || previous == null || previous.Length == 0) return;
            targets = previous.Cast<Object>().ToArray();
            index = previousIndex;
            valueDraft = previousDraft;
        }

        internal void Open(Object target) => Replace(InspectorTargets.SelectPeers(target), 0);
        internal void Select(int next) => Replace(targets, next);

        private void Replace(Object[] nextTargets, int next)
        {
            if (next < 0 || next >= nextTargets.Length || !ConfigFormPreview.IsActive || !InspectorTargets.CanArrange(nextTargets[next]))
                throw new InvalidOperationException("对象已移除或暂时不可用，请重新选择。");

            var source = nextTargets[next];
            if (source is ScriptableObject editable && InspectorDraftSession.IsOpen(editable))
                throw new InvalidOperationException("此配置正在专用编辑器中编辑，请先关闭对应草稿。");
            // Construct the replacement before releasing a previous draft.
            var replacement = source is ScriptableObject asset ? ConfigFormValueDraft.Open(asset) : null;
            var preview = source is MonoBehaviour ? new SerializedObject(source) : null;
            Dispose();
            targets = nextTargets;
            index = next;
            valueDraft = replacement;
            componentView = preview;
        }

        internal void Unbind()
        {
            valueDraft?.Unbind();
            componentView?.Dispose();
            componentView = null;
        }

        public void Dispose()
        {
            Unbind();
            valueDraft?.Dispose();
            valueDraft = null;
            targets = Array.Empty<Object>();
            index = 0;
        }
    }
}
