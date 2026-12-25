using System;
using System.Linq;
using UnityEditor;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace ZeroEngine.Inspector
{
    /// <summary>Read-only prerequisites. Only the command directory can confirm command registration.</summary>
    [Serializable]
    public sealed class InspectorAvailability
    {
        public string unityVersion, version, source, pipelineVersion, connector;
        public bool pipelinePresent, pipelineCompatible, adapterLoaded, odinAdapterLoaded;
        public bool enabled, editorIdle, pending;
        public bool commandsVerified;

        public static InspectorAvailability Read()
        {
            var registered = PackageInfo.GetAllRegisteredPackages();
            var self = registered.FirstOrDefault(p => p.name == InspectorWorkbench.PackageId);
            var pipeline = registered.FirstOrDefault(p => p.name == "com.unity.pipeline");
            var assemblyNames = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetName().Name).ToArray();
            return Evaluate(self?.version, self?.source.ToString(), pipeline?.version,
                assemblyNames.Contains("ZeroEngine.Inspector.Pipeline.Editor"),
                assemblyNames.Contains("ZeroEngine.Inspector.Odin.Editor"));
        }

        internal static InspectorAvailability Evaluate(string version, string source, string pipeline, bool loaded, bool odin)
        {
            // Mirrors the opt-in [1.0.1,2.0.0) assembly. Report unknown builds conservatively.
            bool compatible = Version.TryParse(pipeline, out var v) && v.Major == 1 && v.Build >= 0 &&
                v.Revision < 0 && (v.Minor > 0 || v.Build >= 1);
            return new InspectorAvailability
            {
                version = version ?? "", source = source ?? "", pipelinePresent = !string.IsNullOrEmpty(pipeline),
                pipelineVersion = pipeline ?? "", pipelineCompatible = compatible, adapterLoaded = loaded,
                odinAdapterLoaded = odin, commandsVerified = false,
                unityVersion = UnityEngine.Application.unityVersion,
                enabled = InspectorWorkbench.Enabled, pending = InspectorReview.HasPendingProposal,
                editorIdle = !EditorApplication.isPlayingOrWillChangePlaymode &&
                    !EditorApplication.isCompiling && !EditorApplication.isUpdating,
                connector = string.IsNullOrEmpty(pipeline) ? "absent" : !compatible ? "unsupported" :
                    !loaded ? "adapter-missing" : "adapter-loaded"
            };
        }
    }
}
