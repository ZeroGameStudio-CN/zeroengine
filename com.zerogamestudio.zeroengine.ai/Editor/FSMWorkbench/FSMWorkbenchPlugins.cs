using System;
using System.Collections.Generic;
using UnityEngine.UIElements;

namespace ZeroEngine.AI.Editor
{
    public enum FSMWorkbenchMode : byte
    {
        DataDriven = 0,
        GuardProfile = 1
    }

    public readonly struct FSMWorkbenchContext
    {
        public FSMWorkbenchContext(FSMWorkbenchMode mode, FSMWorkbenchModel model, string selectedNodeId, object targetAsset)
        {
            Mode = mode;
            Model = model;
            SelectedNodeId = selectedNodeId;
            TargetAsset = targetAsset;
        }

        public FSMWorkbenchMode Mode { get; }
        public FSMWorkbenchModel Model { get; }
        public string SelectedNodeId { get; }
        public object TargetAsset { get; }
    }

    /// <summary>
    /// Pluggable detail inspector slot allowing consumer projects (e.g. POB with Odin) to mount custom
    /// state detail drawers while keeping <c>ZeroEngine.AI.Editor</c> strictly Odin-free.
    /// </summary>
    public interface IStateDetailDrawerPlugin
    {
        int PluginOrder { get; }
        bool CanDraw(object target, FSMWorkbenchMode mode);
        VisualElement CreateDetailElement(object target, FSMWorkbenchContext context);
    }

    /// <summary>
    /// Pluggable toolbar/context action extension for project-specific workbench tools.
    /// </summary>
    public interface IStateWorkbenchActionPlugin
    {
        string PluginId { get; }
        string Label { get; }
        int PluginOrder { get; }
        bool IsVisible(in FSMWorkbenchContext context);
        void Execute(in FSMWorkbenchContext context);
    }

    /// <summary>
    /// Central registry for zero-Odin workbench plugins.
    /// </summary>
    public static class FSMWorkbenchPluginRegistry
    {
        private static readonly List<IStateDetailDrawerPlugin> DetailDrawers = new();
        private static readonly List<IStateWorkbenchActionPlugin> ActionPlugins = new();

        public static IReadOnlyList<IStateDetailDrawerPlugin> RegisteredDetailDrawers => DetailDrawers;
        public static IReadOnlyList<IStateWorkbenchActionPlugin> RegisteredActionPlugins => ActionPlugins;

        public static void RegisterDetailDrawer(IStateDetailDrawerPlugin plugin)
        {
            if (plugin == null || DetailDrawers.Contains(plugin)) return;
            DetailDrawers.Add(plugin);
            DetailDrawers.Sort((a, b) => a.PluginOrder.CompareTo(b.PluginOrder));
        }

        public static void UnregisterDetailDrawer(IStateDetailDrawerPlugin plugin)
        {
            if (plugin != null) DetailDrawers.Remove(plugin);
        }

        public static void RegisterActionPlugin(IStateWorkbenchActionPlugin plugin)
        {
            if (plugin == null || ActionPlugins.Contains(plugin)) return;
            ActionPlugins.Add(plugin);
            ActionPlugins.Sort((a, b) => a.PluginOrder.CompareTo(b.PluginOrder));
        }

        public static void UnregisterActionPlugin(IStateWorkbenchActionPlugin plugin)
        {
            if (plugin != null) ActionPlugins.Remove(plugin);
        }

        public static IStateDetailDrawerPlugin ResolveDetailDrawer(object target, FSMWorkbenchMode mode)
        {
            for (int i = 0; i < DetailDrawers.Count; i++)
            {
                if (DetailDrawers[i].CanDraw(target, mode))
                    return DetailDrawers[i];
            }
            return null;
        }
    }
}
