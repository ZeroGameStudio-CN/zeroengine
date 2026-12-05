using System;
using ZeroEngine.BehaviorTree.Integration;

namespace ZeroEngine.BehaviorTree
{
    /// <summary>Host-provided bindings. Factories return fresh nodes for each occurrence in a runtime tree.</summary>
    public sealed class BTAssetBindings
    {
        public Func<string, Func<BTContext, bool>> ResolveCondition { get; set; }
        public Func<string, IBTNode> CreateAction { get; set; }
        public Func<string, RunFSMNode> CreateLegacyFSM { get; set; }
        public Func<BTContext, float, float> DrawWeight { get; set; }
    }
}
