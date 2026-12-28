using System;
using UnityEngine;
using UnityEngine.Scripting;
using ZeroEngine.Core;
using ZeroEngine.World.Presentation;
using ZeroEngine.Audio;

[assembly: AlwaysLinkAssembly]

namespace ZeroEngine.World.Audio
{
    /// <summary>两包同时可用时注册。各实例只订阅自己所在的作用域。</summary>
    public sealed class DoorwayAudioConnection : IDisposable
    {
        public const string Id = "world.audio.doorway";
        private readonly WorldDoorwaySample _source;
        private readonly InteriorAcoustics _target;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterAssembliesLoaded)]
        public static void Register() =>
            ModuleConnections.Declare<WorldDoorwaySample, InteriorAcoustics>(Id, Connect);

        private static IDisposable Connect(WorldDoorwaySample source, InteriorAcoustics target) =>
            new DoorwayAudioConnection(source, target);

        private DoorwayAudioConnection(WorldDoorwaySample source, InteriorAcoustics target)
        {
            _source = source;
            _target = target;
            source.Sampled += target.Advance;
        }

        public void Dispose() => _source.Sampled -= _target.Advance;
    }
}
