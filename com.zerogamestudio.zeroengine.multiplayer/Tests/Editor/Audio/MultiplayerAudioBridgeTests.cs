#if ZE_MULTIPLAYER_HAS_AUDIO
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Audio;
using ZeroEngine.Multiplayer.Audio;
using ZeroEngine.Multiplayer.Replication;

namespace ZeroEngine.Multiplayer.Tests.Audio
{
    public sealed class MultiplayerAudioBridgeTests
    {
        private sealed class FakeAudioService : IAudioEventService
        {
            public readonly List<string> Played = new();
            public readonly List<string> Stopped = new();
            public void Play(AudioEventId eventId, Vector3 position = default) => Played.Add(eventId.Value);
            public void Stop(AudioEventId eventId) => Stopped.Add(eventId.Value);
            public void SetParameter(AudioParameterId parameterId, float value) { }
            public void SetState(AudioParameterId stateGroupId, AudioParameterId stateId) { }
        }

        [Test]
        public void ReplicatedAudioGate_DeduplicatesOneShotsAndCleansUpEntityLoops()
        {
            var svc = new FakeAudioService();
            var gate = new ReplicatedAudioGate(svc);
            gate.BeginEpoch(1u);

            Assert.That(gate.TryPlayOneShot(1u, 10u, "sfx.hit", Vector3.zero, isLocalOwner: true), Is.True);
            Assert.That(gate.TryPlayOneShot(1u, 10u, "sfx.hit", Vector3.zero, isLocalOwner: true), Is.False);
            Assert.That(gate.TryPlayOneShot(1u, 11u, "sfx.remote", Vector3.zero, isLocalOwner: true, ReplicatedAudioAudience.RemoteObserversOnly), Is.False);
            Assert.That(svc.Played.Count, Is.EqualTo(1));

            var entity = new NetworkEntityKey(new NetEntityId(101), 1u);
            Assert.That(gate.TryStartLoop(entity, "sfx.burn_loop", Vector3.zero), Is.True);
            Assert.That(gate.TryStartLoop(entity, "sfx.burn_loop", Vector3.zero), Is.False);
            Assert.That(gate.StopEntityLoops(entity), Is.EqualTo(1));
            Assert.That(svc.Stopped, Is.EqualTo(new[] { "sfx.burn_loop" }));
        }

        [Test]
        public void ReplicatedAudioGate_RefCountsSharedLoopEventAcrossMultipleEntities()
        {
            var svc = new FakeAudioService();
            var gate = new ReplicatedAudioGate(svc);
            gate.BeginEpoch(1u);

            var entityA = new NetworkEntityKey(new NetEntityId(201), 1u);
            var entityB = new NetworkEntityKey(new NetEntityId(202), 1u);

            Assert.That(gate.TryStartLoop(entityA, "sfx.shared_beam", Vector3.zero), Is.True);
            Assert.That(gate.TryStartLoop(entityB, "sfx.shared_beam", Vector3.one), Is.True);
            // Shared AudioEventId starts once on 0->1 transition to prevent phase-stacking.
            Assert.That(svc.Played.Count, Is.EqualTo(1));

            // Stopping entityA must NOT silence entityB's still-active shared loop.
            Assert.That(gate.StopEntityLoops(entityA), Is.EqualTo(1));
            Assert.That(svc.Stopped.Count, Is.EqualTo(0));

            // Stopping entityB releases the final reference and stops the underlying audio event.
            Assert.That(gate.StopEntityLoops(entityB), Is.EqualTo(1));
            Assert.That(svc.Stopped, Is.EqualTo(new[] { "sfx.shared_beam" }));
        }
    }
}
#endif
