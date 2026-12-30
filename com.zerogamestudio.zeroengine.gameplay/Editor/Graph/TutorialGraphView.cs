using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
using UnityEngine;
using UnityEngine.UIElements;

namespace ZeroEngine.Tutorial.Editor
{
    /// <summary>GraphView projection of sequence order. Edges are derived, never a second execution graph.</summary>
    internal sealed class TutorialGraphView : GraphView
    {
        private TutorialSequenceSO sequence;
        internal Action<int> Pick;
        internal Action AddStep;
        internal Action<int> Remove, Duplicate;

        internal TutorialGraphView()
        {
            style.flexGrow = 1;
            SetupZoom(ContentZoomer.DefaultMinScale, ContentZoomer.DefaultMaxScale);
            this.AddManipulator(new ContentDragger());
            this.AddManipulator(new SelectionDragger());
            this.AddManipulator(new RectangleSelector());
            var grid = new GridBackground();
            Insert(0, grid);
            grid.StretchToParentSize();
            var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(
                "Packages/com.zerogamestudio.zeroengine.gameplay/Editor/Graph/TutorialGraphStyles.uss");
            if (sheet != null) styleSheets.Add(sheet);
            nodeCreationRequest = _ => AddStep?.Invoke();
            graphViewChanged = Changed;
            RegisterCallback<KeyDownEvent>(OnKeyDown);
        }

        internal void LoadSequence(TutorialSequenceSO asset, int selected = -1)
        {
            sequence = asset;
            ClearSelection();
            foreach (var edge in edges.ToList()) RemoveElement(edge);
            foreach (var node in nodes.ToList()) RemoveElement(node);
            if (!sequence) return;
            TutorialGraphNode previous = null;
            void Append(TutorialGraphNode node, Vector2 pos)
            {
                node.SetPosition(new Rect(pos, Vector2.zero));
                AddElement(node);
                if (previous != null)
                {
                    var edge = previous.Output.ConnectTo(node.Input);
                    edge.capabilities &= ~(Capabilities.Selectable | Capabilities.Deletable);
                    AddElement(edge);
                }
                previous = node;
            }
            Append(TutorialGraphNode.Start(), new Vector2(35, 100));
            for (int i = 0; i < sequence.StepCount; i++)
            {
                var step = sequence.Steps[i];
                var node = new TutorialStepNode(step, i);
                var position = step?.EditorPosition ?? Vector2.zero;
                Append(node, position == Vector2.zero ? DefaultPosition(i) : position);
                node.RegisterCallback<MouseDownEvent>(e => { if (e.button == 0) Pick?.Invoke(node.StepIndex); });
                if (i == selected) AddToSelection(node);
            }
            Append(TutorialGraphNode.End(), DefaultPosition(sequence.StepCount));
        }

        internal static Vector2 DefaultPosition(int index) => new(275 + 270 * index, 100);

        private GraphViewChange Changed(GraphViewChange change)
        {
            if (!sequence || EditorApplication.isPlayingOrWillChangePlaymode || change.movedElements == null)
                return change;
            var moved = change.movedElements.OfType<TutorialStepNode>().ToList();
            if (moved.Count == 0) return change;
            Undo.RecordObject(sequence, "移动教学节点");
            foreach (var item in moved)
            {
                var step = sequence.GetStep(item.StepIndex);
                if (step != null) step.EditorPosition = item.GetPosition().position;
            }
            EditorUtility.SetDirty(sequence);
            return change;
        }

        public override void BuildContextualMenu(ContextualMenuPopulateEvent evt)
        {
            if (!sequence || EditorApplication.isPlayingOrWillChangePlaymode) return;
            evt.menu.AppendAction("添加步骤", _ => AddStep?.Invoke());
            var element = evt.target as VisualElement;
            var node = element as TutorialStepNode ?? element?.GetFirstAncestorOfType<TutorialStepNode>();
            if (node == null) return;
            evt.menu.AppendAction("复制此步骤", _ => Duplicate?.Invoke(node.StepIndex));
            evt.menu.AppendAction("移除此步骤", _ => Remove?.Invoke(node.StepIndex));
        }

        private void OnKeyDown(KeyDownEvent evt)
        {
            if (selection.Count != 1 || selection[0] is not TutorialStepNode node) return;
            if (evt.keyCode == KeyCode.Delete) Remove?.Invoke(node.StepIndex);
            else if (evt.keyCode == KeyCode.D && evt.actionKey) Duplicate?.Invoke(node.StepIndex);
            else return;
            evt.StopPropagation();
        }

        public override List<Port> GetCompatiblePorts(Port startPort, NodeAdapter adapter) => new();
    }
}
