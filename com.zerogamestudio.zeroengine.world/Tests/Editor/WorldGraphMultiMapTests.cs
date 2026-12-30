using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.World.Editor.WorldGraph;
using ZeroEngine.World.WorldGraph;

namespace ZeroEngine.World.Tests.Editor
{
    public sealed class WorldGraphMultiMapTests
    {
        private readonly List<UnityEngine.Object> _owned = new();

        [TearDown]
        public void TearDown()
        {
            foreach (var obj in _owned) if (obj != null) UnityEngine.Object.DestroyImmediate(obj);
            _owned.Clear();
        }

        [Test]
        public void TryResolveFastTravel_ResolvesSameGraphAndCrossGraphRoutes()
        {
            var bianjing = CreateGraph("world.bianjing", "region.bianjing", "cell.bianjing.city", "Bianjing_City",
                new[]
                {
                    new WorldAnchorDefinition("anchor.bj.spawn", "Bridge", WorldAnchorKind.FastTravel, Vector3.zero, Vector3.forward),
                    new WorldAnchorDefinition("anchor.bj.garden", "Garden", WorldAnchorKind.FastTravel, Vector3.right * 10f, Vector3.forward)
                },
                new[] { new WorldTravelLinkDefinition("link.bj.return", "anchor.bj.garden", "anchor.bj.spawn", WorldTravelMode.FastTravel, true) },
                new[] { new WorldFastTravelNodeDefinition("fast.bj.bridge", "anchor.bj.spawn", "fact.bj.bridge") });

            var shaolin = CreateGraph("world.shaolin", "region.shaolin", "cell.shaolin.gate", "Shaolin_Gate",
                new[] { new WorldAnchorDefinition("anchor.sl.gate", "Shaolin Gate", WorldAnchorKind.FastTravel, Vector3.zero, Vector3.forward) },
                Array.Empty<WorldTravelLinkDefinition>(),
                new[] { new WorldFastTravelNodeDefinition("fast.sl.gate", "anchor.sl.gate", "fact.sl.gate") });

            var network = Track(ScriptableObject.CreateInstance<WorldGraphConnectionNetworkSO>());
            network.ConfigureForTests(new[]
            {
                new WorldGraphConnectionDefinition("conn.bj_to_sl", "world.bianjing", "cell.bianjing.city", "boundary.bj.east", "anchor.bj.spawn",
                    "world.shaolin", "WorldGraph/Shaolin", "cell.shaolin.gate", "anchor.sl.gate", WorldTravelMode.FastTravel)
            });

            Assert.That(network.TryResolveFastTravel(bianjing, "cell.bianjing.city", bianjing, "fast.bj.bridge", null, out var sameRoute), Is.True);
            Assert.That(sameRoute.IsCrossGraph, Is.False);
            Assert.That(sameRoute.LinkOrConnectionId, Is.EqualTo("link.bj.return"));
            Assert.That(sameRoute.TargetAnchorId, Is.EqualTo("anchor.bj.spawn"));

            Assert.That(network.TryResolveFastTravel(bianjing, "cell.bianjing.city", shaolin, "fast.sl.gate", null, out var crossRoute), Is.True);
            Assert.That(crossRoute.IsCrossGraph, Is.True);
            Assert.That(crossRoute.TargetWorldGraphId, Is.EqualTo("world.shaolin"));
            Assert.That(crossRoute.TargetCellId, Is.EqualTo("cell.shaolin.gate"));
            Assert.That(crossRoute.TargetAnchorId, Is.EqualTo("anchor.sl.gate"));
            Assert.That(crossRoute.TargetGraphAddress, Is.EqualTo("WorldGraph/Shaolin"));
            Assert.That(crossRoute.LinkOrConnectionId, Is.EqualTo("conn.bj_to_sl"));
            Assert.That(network.GetReferencedGraphIds(), Is.EqualTo(new[] { "world.bianjing", "world.shaolin" }));
        }

        [Test]
        public void ValidateAll_DetectsCrossMapDuplicatesAndBrokenConnections()
        {
            var g1 = CreateGraph("world.bianjing", "region.bianjing", "cell.shared", "SharedScene",
                new[] { new WorldAnchorDefinition("anchor.a", "A", WorldAnchorKind.Spawn, Vector3.zero, Vector3.forward) });
            var g2 = CreateGraph("world.shaolin", "region.shaolin", "cell.shared", "SharedScene",
                new[] { new WorldAnchorDefinition("anchor.b", "B", WorldAnchorKind.Spawn, Vector3.zero, Vector3.forward) });

            var network = Track(ScriptableObject.CreateInstance<WorldGraphConnectionNetworkSO>());
            network.ConfigureForTests(new[]
            {
                new WorldGraphConnectionDefinition("conn.bad", "world.bianjing", "cell.shared", "", "anchor.a",
                    "world.missing", "WorldGraph/Missing", "cell.missing", "anchor.missing", WorldTravelMode.FastTravel)
            });

            var p1 = CreateProfile(g1, "world.bianjing", "cell.shared", "anchor.a", network);
            var p2 = CreateProfile(g2, "world.shaolin", "cell.shared", "anchor.b", network);

            var issues = WorldGraphGraduationRunner.ValidateAll(new[] { p1, p2 }, network);
            var codes = issues.Select(i => i.Code).ToArray();
            Assert.That(codes, Does.Contain("WORLD_GRADUATION_CROSS_MAP_CELL_ID_DUPLICATE"));
            Assert.That(codes, Does.Contain("WORLD_GRADUATION_CROSS_MAP_SCENE_ADDRESS_DUPLICATE"));
            Assert.That(codes, Does.Contain("WORLD_GRAPH_CONNECTION_TARGET_GRAPH_MISSING"));
        }

        [Test]
        public void WorkbenchSession_SupportsMultipleMapsSwitchingAndBatchValidation()
        {
            var g1 = CreateGraph("world.bianjing", "region.bianjing", "cell.bj.city", "Bianjing_City",
                new[] { new WorldAnchorDefinition("anchor.bj.spawn", "Bridge", WorldAnchorKind.Spawn, Vector3.zero, Vector3.forward) });
            var g2 = CreateGraph("world.shaolin", "region.shaolin", "cell.sl.gate", "Shaolin_Gate",
                new[] { new WorldAnchorDefinition("anchor.sl.spawn", "Gate", WorldAnchorKind.Spawn, Vector3.zero, Vector3.forward) });

            var p1 = CreateProfile(g1, "world.bianjing", "cell.bj.city", "anchor.bj.spawn", null);
            var p2 = CreateProfile(g2, "world.shaolin", "cell.sl.gate", "anchor.sl.spawn", null);

            var session = new WorldGraphWorkbenchSession("Multi-Map Workbench", new[] { p1, p2 });
            Assert.That(session.Profiles.Count, Is.EqualTo(2));
            Assert.That(session.CurrentSnapshot.WorldGraphId, Is.EqualTo("world.bianjing"));

            session.SelectProfile(1);
            Assert.That(session.SelectedProfileIndex, Is.EqualTo(1));
            Assert.That(session.CurrentSnapshot.WorldGraphId, Is.EqualTo("world.shaolin"));

            Assert.That(session.TryExecuteAction(WorldGraphWorkbenchModel.RunAllMapsValidationActionId, out var error), Is.True, error);
            Assert.That(session.CurrentSnapshot.History.Count, Is.EqualTo(1));
            Assert.That(session.CurrentSnapshot.History[0].Mode, Is.EqualTo(WorldGraphWorkbenchRunMode.AllMapsValidation));
            Assert.That(session.CurrentSnapshot.HasBlockingIssues, Is.False);
        }

        private WorldGraphSO CreateGraph(string graphId, string regionId, string cellId, string sceneAddr,
            WorldAnchorDefinition[] anchors, WorldTravelLinkDefinition[] links = null, WorldFastTravelNodeDefinition[] nodes = null)
        {
            var g = Track(ScriptableObject.CreateInstance<WorldGraphSO>());
            var cell = new WorldCellDefinition(cellId, cellId, WorldCellKind.Outdoor, sceneAddr, WorldCellLayer.All, 1, anchors, Array.Empty<WorldStreamingBoundaryDefinition>());
            g.ConfigureForTests(graphId, new[] { new WorldRegionDefinition(regionId, regionId, new[] { cell }) }, links, nodes);
            return g;
        }

        private static WorldGraphGraduationProfile CreateProfile(WorldGraphSO graph, string id, string startCell, string startAnchor, WorldGraphConnectionNetworkSO network) =>
            new(graph, $"Assets/Data/World/{id}.asset", id, startCell, startAnchor,
                Array.Empty<WorldTravelMode>(), Array.Empty<WorldAddressablesGroupContract>(), Array.Empty<WorldAddressableAssetContract>(),
                null, null, null, null, null, null, null, null, null, null, false, network);

        private T Track<T>(T obj) where T : UnityEngine.Object { _owned.Add(obj); return obj; }
    }
}
