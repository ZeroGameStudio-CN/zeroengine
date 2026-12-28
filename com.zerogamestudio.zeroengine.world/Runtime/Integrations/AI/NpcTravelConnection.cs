using System;
using UnityEngine;
using UnityEngine.Scripting;
using ZeroEngine.Core;
using ZeroEngine.World.WorldGraph;
using ZeroEngine.AI.NPCSchedule;

[assembly: AlwaysLinkAssembly]

namespace ZeroEngine.World.AI
{
    /// <summary>两包同时可用时注册。各实例只订阅自己所在的作用域。</summary>
    public sealed class NpcTravelConnection : IDisposable
    {
        public const string Id = "world.ai.travel";
        private readonly WorldTravelTimeline _source;
        private readonly NpcJourneys _target;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterAssembliesLoaded)]
        public static void Register() =>
            ModuleConnections.Declare<WorldTravelTimeline, NpcJourneys>(Id, Connect);

        private static IDisposable Connect(WorldTravelTimeline source, NpcJourneys target) =>
            new NpcTravelConnection(source, target);

        private NpcTravelConnection(WorldTravelTimeline source, NpcJourneys target)
        {
            _source = source;
            _target = target;
            target.AdvanceTo(source.Now);
            source.Advanced += target.AdvanceTo;
        }

        public void Dispose() => _source.Advanced -= _target.AdvanceTo;
    }
}
