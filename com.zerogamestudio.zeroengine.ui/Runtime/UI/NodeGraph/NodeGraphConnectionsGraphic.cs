using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.UI.NodeGraph
{
    /// <summary>
    /// Project-neutral UGUI <see cref="MaskableGraphic"/> rendering node-graph connections, directional arrows,
    /// compact rank arcs, outer 4-corner orbital focus reticles, GPU-animated ambient progression pulses,
    /// and confirmed unlock arrival feedback built on <see cref="ConnectionFlowPreset"/>.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(CanvasRenderer))]
    public sealed class NodeGraphConnectionsGraphic : MaskableGraphic
    {
        public const string DefaultEmissionShaderResourcePath = "ZeroEngine/UI/NodeGraphDisplayEmission";
        public const string DefaultEmissionShaderName = "ZeroEngine/UI/NodeGraphDisplayEmission";

        private const int CurveSteps = 12;
        private const int RankArcSteps = 8;

        private const float ClusterDepartureTime = 0.30f;
        private const float ClusterSignalEnd = 1.00f;
        private const float ClusterPulseSpan = 0.16f;
        private const float FrontierArrival = ClusterDepartureTime +
            (ClusterSignalEnd - ClusterDepartureTime) * ((1f + ClusterPulseSpan) / (1f + 2f * ClusterPulseSpan));
        private const float FrontierFlashDuration = 0.34f;
        private const float BranchLightStart = 0.25f;
        private const float BranchLightDuration = 0.50f;
        private const float ClusterFeedbackEnd = FrontierArrival + FrontierFlashDuration;

        private static readonly int TimePropertyId = Shader.PropertyToID("_ZENodeGraphTime");
        private static readonly int NodeGraphFlowPropertyId = Shader.PropertyToID("_NodeGraphConnectionFlow");
        private static readonly int LegacyGrowthFlowPropertyId = Shader.PropertyToID("_GrowthConnectionFlow");

        private readonly struct EdgePath
        {
            public readonly Vector2 Start;
            public readonly Vector2 Control;
            public readonly Vector2 Tip;
            public readonly Color Color;
            public readonly string SourceId;
            public readonly string TargetId;
            public readonly bool Live;
            public readonly bool Invested;
            public readonly bool Bidirectional;

            public EdgePath(
                Vector2 start,
                Vector2 control,
                Vector2 tip,
                Color color,
                string sourceId,
                string targetId,
                bool live,
                bool invested,
                bool bidirectional)
            {
                Start = start;
                Control = control;
                Tip = tip;
                Color = color;
                SourceId = sourceId;
                TargetId = targetId;
                Live = live;
                Invested = invested;
                Bidirectional = bidirectional;
            }

            public bool Feeds(string id) => Live && (TargetId == id || (Bidirectional && Invested && SourceId == id));
        }

        private readonly struct NodeFrame
        {
            public readonly string Id;
            public readonly Vector2 Position;
            public readonly NodeGraphShape Shape;
            public readonly Vector2 Size;
            public readonly float Scale;
            public readonly int Rank;
            public readonly int MaxRank;
            public readonly Color Filled;

            public NodeFrame(
                string id,
                Vector2 position,
                NodeGraphShape shape,
                Vector2 size,
                float scale,
                int rank,
                int maxRank,
                Color filled)
            {
                Id = id;
                Position = position;
                Shape = shape;
                Size = size;
                Scale = Mathf.Clamp(scale, 0.25f, 3f);
                Rank = rank;
                MaxRank = maxRank;
                Filled = filled;
            }
        }

        private readonly List<EdgePath> paths = new();
        private readonly List<NodeFrame> rankNodes = new();
        private readonly Dictionary<string, NodeFrame> nodeFrames = new(StringComparer.Ordinal);
        private readonly Dictionary<string, NodeGraphNodeSnapshot> nodeLookup = new(StringComparer.Ordinal);
        private readonly HashSet<string> openedByPurchase = new(StringComparer.Ordinal);
        private readonly HashSet<string> affordableNodes = new(StringComparer.Ordinal);
        private readonly HashSet<string> masteredNodes = new(StringComparer.Ordinal);
        private HashSet<string> reachableNodes = new(StringComparer.Ordinal);
        private HashSet<string> previousReachableNodes = new(StringComparer.Ordinal);

        private readonly Vector2[] points = new Vector2[CurveSteps + 1];
        private readonly Vector2[] normals = new Vector2[CurveSteps + 1];

        private NodeGraphPalette palette = NodeGraphPalette.Default;
        private NodeGraphVisualOptions options = NodeGraphVisualOptions.Default;
        private Vector2 center;
        private float elapsedTime;

        private string highlightedNode;
        private string focusNode;
        private float focusBlend;

        private string feedbackNode;
        private string purchaseLead;
        private int feedbackRank;
        private bool feedbackMastered;
        private float feedbackAge = -1f;

        private Material appliedEmission;
        private Material ownedEmission;
        private Material previousMaterial;

        /// <summary>Optional clock provider returning unscaled delta time in seconds. Defaults to <see cref="Time.unscaledDeltaTime"/>.</summary>
        public Func<float> DeltaTimeProvider { get; set; }

        /// <summary>Directed prerequisite count (a reciprocal pair contributes 2 logical prerequisites on 1 shared rail).</summary>
        public int ConnectionCount { get; private set; }
        public int RankIndicatorCount => rankNodes.Count;
        public bool HasPurchaseFeedback => feedbackAge >= 0f;
        public string HighlightedNodeId => highlightedNode;
        public float FocusBlend => focusBlend;
        public float ElapsedTime => elapsedTime;
        public bool HasEmissionMaterial => appliedEmission != null;

        public void SetSuppressPurchaseArrival(bool suppress)
        {
            options.SuppressPurchaseArrival = suppress;
            SetVerticesDirty();
        }

        /// <summary>Creates and binds a runtime material using ZeroEngine's built-in node-graph emission shader.</summary>
        public bool UseDefaultEmissionMaterial()
        {
            Shader shader = Resources.Load<Shader>(DefaultEmissionShaderResourcePath) ?? Shader.Find(DefaultEmissionShaderName);
            if (!shader) return false;
            ClearEmissionMaterial();
            ownedEmission = new Material(shader)
            {
                name = "NodeGraphDisplayEmissionRuntime",
                hideFlags = HideFlags.HideAndDontSave
            };
            ownedEmission.SetFloat(TimePropertyId, elapsedTime);
            BindEmissionInternal(ownedEmission);
            return true;
        }

        /// <summary>
        /// Binds an optional custom emission material template. If the template defines <c>_ZENodeGraphTime</c>,
        /// a lightweight runtime copy is created so this graphic can advance its shader clock safely.
        /// </summary>
        public void SetEmissionMaterial(Material template)
        {
            if (template && !SupportsConnectionFlow(template)) template = null;
            if (!template)
            {
                ClearEmissionMaterial();
                return;
            }

            if (template == appliedEmission) return;
            ClearEmissionMaterial();

            if (template.HasProperty(TimePropertyId))
            {
                ownedEmission = new Material(template)
                {
                    name = template.name + "_NodeGraphRuntime",
                    hideFlags = HideFlags.HideAndDontSave
                };
                ownedEmission.SetFloat(TimePropertyId, elapsedTime);
                BindEmissionInternal(ownedEmission);
            }
            else
            {
                BindEmissionInternal(template);
            }
        }

        public void Present(
            IReadOnlyList<NodeGraphNodeSnapshot> nodes,
            IReadOnlyList<NodeGraphEdgeSnapshot> edges,
            NodeGraphPalette? customPalette = null,
            NodeGraphVisualOptions? customOptions = null)
        {
            palette = customPalette ?? NodeGraphPalette.Default;
            options = customOptions ?? NodeGraphVisualOptions.Default;

            paths.Clear();
            rankNodes.Clear();
            nodeFrames.Clear();
            nodeLookup.Clear();
            affordableNodes.Clear();
            masteredNodes.Clear();
            (previousReachableNodes, reachableNodes) = (reachableNodes, previousReachableNodes);
            reachableNodes.Clear();
            ConnectionCount = 0;

            if (nodes == null || nodes.Count == 0)
            {
                StopPurchaseFeedback();
                center = Vector2.zero;
                SetVerticesDirty();
                return;
            }

            if (!options.DisplayMode)
            {
                feedbackNode = null;
                feedbackMastered = false;
                feedbackAge = -1f;
                focusBlend = string.IsNullOrEmpty(highlightedNode) ? 0f : 1f;
            }

            Rect bounds = NodeGraphGeometry.ComputeBounds(nodes);
            center = bounds.center;
            rectTransform.anchorMin = rectTransform.anchorMax = rectTransform.pivot = Vector2.one * 0.5f;
            rectTransform.sizeDelta = Vector2.Max(Vector2.one, bounds.size + Vector2.one * 32f);

            for (int i = 0; i < nodes.Count; i++)
            {
                var node = nodes[i];
                if (string.IsNullOrEmpty(node.Id)) continue;
                nodeLookup[node.Id] = node;
                if (options.ConstellationMotion && node.IsMastered) masteredNodes.Add(node.Id);
                if (options.ConstellationMotion && node.IsUnlocked) reachableNodes.Add(node.Id);
                if (options.ConstellationMotion && node.IsUnlocked && !node.IsInvested && node.IsAffordable)
                    affordableNodes.Add(node.Id);

                Color filled = node.RankFillOverride ?? (node.IsMastered ? palette.MasterySignal : palette.ConnectionInvested);
                filled.a = 1f;

                var frame = new NodeFrame(
                    node.Id,
                    node.Position - center,
                    node.Shape,
                    node.Size,
                    node.Scale,
                    node.Rank,
                    node.MaxRank,
                    filled);
                nodeFrames[node.Id] = frame;
                if (node.ShowCompactRank && NodeGraphGeometry.UsesCompactRank(node.MaxRank))
                    rankNodes.Add(frame);
            }

            if (edges != null && edges.Count > 0)
            {
                var seen = new HashSet<(string source, string target)>();
                var reciprocalPairs = new HashSet<(string source, string target)>();
                for (int i = 0; i < edges.Count; i++)
                {
                    var edge = edges[i];
                    if (string.IsNullOrEmpty(edge.SourceId) || string.IsNullOrEmpty(edge.TargetId)) continue;
                    reciprocalPairs.Add((edge.SourceId, edge.TargetId));
                }

                float curve = Mathf.Clamp(options.ConnectionCurve, 0f, 0.15f);
                for (int i = 0; i < edges.Count; i++)
                {
                    var edge = edges[i];
                    if (string.IsNullOrEmpty(edge.SourceId) || string.IsNullOrEmpty(edge.TargetId) || edge.SourceId == edge.TargetId)
                        continue;
                    if (!nodeLookup.TryGetValue(edge.SourceId, out var source) || !nodeLookup.TryGetValue(edge.TargetId, out var target))
                        continue;
                    if (!seen.Add((edge.SourceId, edge.TargetId))) continue;

                    bool reciprocal = edge.Bidirectional || reciprocalPairs.Contains((edge.TargetId, edge.SourceId));
                    if (reciprocal && !NodeGraphGeometry.IsReciprocalSource(source.Id, target.Id, source.Rank, target.Rank))
                        continue;

                    Vector2 delta = target.Position - source.Position;
                    float fromClearance = RankClearance(source, delta, options.CompactLowerRankClearance);
                    float toClearance = RankClearance(target, -delta, options.CompactLowerRankClearance);

                    if (!NodeGraphGeometry.TryCurve(
                            source.Position, source.Shape, source.Size, source.Scale,
                            target.Position, target.Shape, target.Size, target.Scale,
                            curve,
                            out var start, out var control, out var tip,
                            fromClearance, toClearance, edge.OutwardArc))
                    {
                        continue;
                    }

                    bool live = source.IsInvested && (target.IsUnlocked || target.IsInvested);
                    bool invested = source.IsInvested && target.IsInvested;
                    Color tint = invested ? palette.ConnectionInvested
                        : live ? palette.ConnectionAvailable
                        : palette.ConnectionLocked;

                    paths.Add(new EdgePath(
                        start - center,
                        control - center,
                        tip - center,
                        tint,
                        source.Id,
                        target.Id,
                        live,
                        invested,
                        reciprocal));
                    ConnectionCount += reciprocal ? 2 : 1;
                }
            }

            if (HasPurchaseFeedback &&
                (!nodeLookup.TryGetValue(feedbackNode, out var currentFeedbackNode) ||
                 currentFeedbackNode.Rank <= 0 ||
                 (options.ConstellationMotion && currentFeedbackNode.Rank != feedbackRank)))
            {
                StopPurchaseFeedback();
            }

            raycastTarget = false;
            SetVerticesDirty();
        }

        public void SetHighlightedNode(string id)
        {
            if (highlightedNode == id) return;
            highlightedNode = id;
            if (!string.IsNullOrEmpty(id))
            {
                focusNode = id;
                if (options.DisplayMode) focusBlend = 0f;
            }
            if (!options.DisplayMode) focusBlend = string.IsNullOrEmpty(id) ? 0f : 1f;
            SetVerticesDirty();
        }

        public bool PlayPurchaseFeedback(string id)
        {
            if (!options.DisplayMode || !isActiveAndEnabled || string.IsNullOrEmpty(id) ||
                !nodeLookup.TryGetValue(id, out var node) || node.Rank <= 0 || !nodeFrames.ContainsKey(id))
            {
                return false;
            }

            feedbackNode = id;
            feedbackRank = node.Rank;
            feedbackMastered = node.IsMastered;
            feedbackAge = 0f;
            openedByPurchase.Clear();
            purchaseLead = null;

            if (options.ConstellationMotion && feedbackRank == 1)
            {
                float shortest = float.PositiveInfinity;
                for (int i = 0; i < paths.Count; i++)
                {
                    var path = paths[i];
                    if (!path.Live || path.Invested || path.SourceId != id ||
                        !reachableNodes.Contains(path.TargetId) || previousReachableNodes.Contains(path.TargetId))
                    {
                        continue;
                    }
                    openedByPurchase.Add(path.TargetId);
                    float sqrLength = (path.Tip - path.Start).sqrMagnitude;
                    if (sqrLength < shortest || (sqrLength == shortest && string.CompareOrdinal(path.TargetId, purchaseLead) < 0))
                    {
                        shortest = sqrLength;
                        purchaseLead = path.TargetId;
                    }
                }
            }

            SetVerticesDirty();
            return true;
        }

        public void StopPurchaseFeedback()
        {
            feedbackNode = null;
            feedbackRank = 0;
            feedbackMastered = false;
            feedbackAge = -1f;
            openedByPurchase.Clear();
            purchaseLead = null;
            SetVerticesDirty();
        }

        public void AdvancePresentation(float deltaTime)
        {
            if (!float.IsFinite(deltaTime) || deltaTime <= 0f) return;
            float dt = Mathf.Min(deltaTime, 0.05f);
            elapsedTime += dt;
            if (ownedEmission) ownedEmission.SetFloat(TimePropertyId, elapsedTime);

            float next = Mathf.MoveTowards(focusBlend, string.IsNullOrEmpty(highlightedNode) ? 0f : 1f, dt / 0.16f);
            bool changed = next != focusBlend || HasPurchaseFeedback;
            focusBlend = next;
            if (focusBlend == 0f && string.IsNullOrEmpty(highlightedNode)) focusNode = null;
            if (HasPurchaseFeedback)
            {
                feedbackAge += dt;
                if (feedbackAge >= (options.ConstellationMotion ? ClusterFeedbackEnd : 1.05f))
                    StopPurchaseFeedback();
            }
            if (changed) SetVerticesDirty();
        }

        public void SetView(Vector2 pan, float effectiveZoom)
        {
            rectTransform.localScale = Vector3.one * effectiveZoom;
            rectTransform.anchoredPosition = pan + center * effectiveZoom;
        }

        public void Clear()
        {
            paths.Clear();
            rankNodes.Clear();
            nodeFrames.Clear();
            nodeLookup.Clear();
            reachableNodes.Clear();
            previousReachableNodes.Clear();
            openedByPurchase.Clear();
            affordableNodes.Clear();
            masteredNodes.Clear();
            ConnectionCount = 0;
            highlightedNode = focusNode = feedbackNode = purchaseLead = null;
            feedbackRank = 0;
            feedbackMastered = false;
            focusBlend = 0f;
            feedbackAge = -1f;
            center = Vector2.zero;
            SetVerticesDirty();
        }

        /// <summary>Populates <paramref name="vh"/> directly for deterministic inspection and unit tests.</summary>
        public void PopulateMesh(VertexHelper vh) => OnPopulateMesh(vh);

        private void Update()
        {
            if (!options.DisplayMode && !ownedEmission) return;
            float dt = DeltaTimeProvider != null ? DeltaTimeProvider() : Time.unscaledDeltaTime;
            AdvancePresentation(dt);
        }

        protected override void OnDisable()
        {
            Clear();
            base.OnDisable();
        }

        protected override void OnDestroy()
        {
            ClearEmissionMaterial();
            base.OnDestroy();
        }

        private static bool SupportsConnectionFlow(Material candidate) =>
            candidate.HasProperty(NodeGraphFlowPropertyId) || candidate.HasProperty(LegacyGrowthFlowPropertyId);

        private void BindEmissionInternal(Material emission)
        {
            previousMaterial = material;
            appliedEmission = emission;
            material = emission;
        }

        private void ClearEmissionMaterial()
        {
            if (appliedEmission && material == appliedEmission) material = previousMaterial;
            appliedEmission = previousMaterial = null;
            if (ownedEmission)
            {
                if (Application.isPlaying) Destroy(ownedEmission);
                else DestroyImmediate(ownedEmission);
                ownedEmission = null;
            }
        }

        private static float RankClearance(in NodeGraphNodeSnapshot node, Vector2 toward, bool lowerArcOnly)
        {
            if (!node.ShowCompactRank || !NodeGraphGeometry.UsesCompactRank(node.MaxRank)) return 0f;
            if (lowerArcOnly && toward.y > -0.5f * toward.magnitude) return 0f;
            return 12f * node.Scale;
        }

        private int RankOf(string id) => !string.IsNullOrEmpty(id) && nodeLookup.TryGetValue(id, out var node) ? node.Rank : 0;

        protected override void OnPopulateMesh(VertexHelper helper)
        {
            helper.Clear();
            if (paths.Count == 0 && rankNodes.Count == 0 && nodeFrames.Count == 0) return;

            float width = Mathf.Clamp(options.ConnectionWidth, 0.5f, 5f);
            float arrowSize = Mathf.Clamp(options.ConnectionArrowSize, 2f, 12f);
            bool displayMode = options.DisplayMode;
            bool constellationMotion = options.ConstellationMotion && displayMode;
            float unfocusedOpacity = constellationMotion ? 0.28f : displayMode ? 0.45f : 0.50f;
            bool purchasing = displayMode && HasPurchaseFeedback;
            bool focusingChart = constellationMotion && !string.IsNullOrEmpty(focusNode) && focusBlend > 0.01f;
            bool focusIsLocked = focusingChart && !reachableNodes.Contains(focusNode) && RankOf(focusNode) <= 0;

            for (int p = 0; p < paths.Count; p++)
            {
                var path = paths[p];
                bool related = !string.IsNullOrEmpty(focusNode) && (path.SourceId == focusNode || path.TargetId == focusNode);
                bool missingPrereqForFocus = focusIsLocked && related && !path.Live &&
                    (path.TargetId == focusNode || (path.Bidirectional && path.SourceId == focusNode));

                Color tint = path.Color;
                if (related)
                {
                    if (missingPrereqForFocus)
                        tint = Color.Lerp(tint, palette.MissingPrereqSignal, 0.78f * focusBlend);
                    else if (constellationMotion && path.Invested)
                        tint = Color.Lerp(tint, palette.MasterySignal, 0.42f * focusBlend);
                    else if (constellationMotion && path.Live && path.SourceId == focusNode)
                        tint = Color.Lerp(tint, palette.ReachableSignal, 0.55f * focusBlend);
                    else
                        tint = Color.Lerp(tint, new Color(0.82f, 0.90f, 0.85f, 0.95f), 0.35f * focusBlend);
                }
                else
                {
                    tint.a *= Mathf.Lerp(1f, unfocusedOpacity, focusBlend);
                }

                if (constellationMotion && purchasing)
                    tint = Color.Lerp(tint, palette.ReachableSignal, SecondaryUnlockLight(path));

                float stroke = width * (path.Live ? (displayMode ? (path.Invested ? 0.86f : 0.74f) : 1f) : 0.62f)
                    * (related ? Mathf.Lerp(1f, missingPrereqForFocus ? 1.32f : 1.28f, focusBlend) : 1f);

                Color signal = tint;
                if (constellationMotion && path.Live) tint.a *= path.Invested ? 0.78f : 0.86f;

                for (int i = 0; i <= CurveSteps; i++)
                {
                    float t = i / (float)CurveSteps;
                    float u = 1f - t;
                    points[i] = u * u * path.Start + 2f * u * t * path.Control + t * t * path.Tip;
                    Vector2 tangent = (u * (path.Control - path.Start) + t * (path.Tip - path.Control)).normalized;
                    normals[i] = new Vector2(-tangent.y, tangent.x);
                }

                if (constellationMotion && (path.Live || related))
                {
                    Color trough = palette.DarkCasing;
                    trough.a *= tint.a;
                    AddStrip(helper, -stroke * 0.5f - 1.6f, stroke * 0.5f + 1.6f, trough, trough);
                }

                Color halo = tint;
                if (displayMode)
                {
                    halo.a *= path.Invested ? 0.16f : path.Live ? 0.075f : missingPrereqForFocus ? 0.10f : 0.018f;
                    Color transparent = halo;
                    transparent.a = 0f;
                    AddStrip(helper, -stroke * 0.5f - 1.7f, -stroke * 0.5f, transparent, halo);
                    AddStrip(helper, stroke * 0.5f, stroke * 0.5f + 1.7f, halo, transparent);
                }
                else
                {
                    halo.a *= path.Live ? 0.08f : 0.025f;
                    AddStrip(helper, -stroke * 0.5f - 1.2f, stroke * 0.5f + 1.2f, halo, halo);
                }

                AddStrip(helper, -stroke * 0.5f, stroke * 0.5f, tint, tint);
                Color clear = tint;
                clear.a = 0f;
                AddStrip(helper, stroke * 0.5f, stroke * 0.5f + 0.8f, tint, clear);
                AddStrip(helper, -stroke * 0.5f - 0.8f, -stroke * 0.5f, clear, tint);

                if (constellationMotion && !path.Live)
                {
                    Vector2 mid = points[CurveSteps / 2];
                    Color bead = tint;
                    bead.a *= missingPrereqForFocus ? 0.85f : 0.65f;
                    AddDiamondBead(helper, mid, missingPrereqForFocus ? 3.2f : 2.2f, bead);
                }

                var flow = constellationMotion ? ResolveConstellationFlow(path, purchasing, focusingChart) : ConnectionFlow.None;
                if (appliedEmission && path.Live && (!constellationMotion || (!purchasing && flow == ConnectionFlow.Forward)))
                    AddAmbientFlow(helper, path, stroke, signal, constellationMotion);
                if (purchasing) AddPurchaseSignal(helper, path, stroke, flow, constellationMotion);

                if ((!constellationMotion || !path.Bidirectional) && related && focusBlend > 0.01f)
                {
                    float length = Mathf.Min(arrowSize * (displayMode ? 0.74f : 1f), Vector2.Distance(path.Start, path.Tip) * 0.25f);
                    Color arrowTint = tint;
                    arrowTint.a *= focusBlend;
                    AddArrow(helper, path.Tip, (path.Tip - path.Control).normalized, length, stroke, arrowTint);
                    if (path.Bidirectional && (path.Invested || !path.Live))
                        AddArrow(helper, path.Start, (path.Start - path.Control).normalized, length, stroke, arrowTint);
                }
            }

            if (constellationMotion && appliedEmission) AddNodeAmbientRings(helper, focusingChart);

            for (int r = 0; r < rankNodes.Count; r++)
            {
                var rank = rankNodes[r];
                float opacity = rank.Id != focusNode ? Mathf.Lerp(1f, 0.82f, focusBlend) : 1f;
                float step = 120f / rank.MaxRank;
                float gap = Mathf.Min(7f, step * 0.28f);
                bool mastered = rank.Rank >= rank.MaxRank;
                if (constellationMotion && mastered)
                {
                    Color rail = palette.MasterySignal;
                    rail.a = 0.26f * opacity;
                    AddRankArc(helper, rank, 212f, 328f, 1.35f * Mathf.Max(0.7f, rank.Scale), rail, 13.8f);
                }

                for (int tick = 0; tick < rank.MaxRank; tick++)
                {
                    bool invested = tick < rank.Rank;
                    Color tint = invested ? rank.Filled : palette.RankTrackEmpty;
                    tint.a *= opacity;
                    float first = 210f + tick * step + gap * 0.5f;
                    float last = 210f + (tick + 1) * step - gap * 0.5f;
                    float scale = Mathf.Max(0.7f, rank.Scale);
                    float stroke = (invested ? 4.2f : 2.5f) * scale * (displayMode ? 0.70f : 1f);
                    if (!displayMode)
                    {
                        AddRankArc(helper, rank, first, last, stroke + 2f * scale, new Color(0.01f, 0.025f, 0.035f, 0.92f * opacity));
                    }
                    else if (constellationMotion && invested)
                    {
                        Color glow = rank.Filled;
                        glow.a = 0.22f * opacity;
                        AddRankArc(helper, rank, first, last, stroke + 2.6f * scale, glow);
                    }
                    AddRankArc(helper, rank, first, last, stroke, tint);
                    if (constellationMotion && appliedEmission && !purchasing && invested && tick == rank.Rank - 1)
                        AddRankSignals(helper, rank, first, last, stroke, opacity, focusingChart);
                }
            }

            if (focusingChart) AddFocusReticle(helper);
            AddPurchaseArrival(helper, constellationMotion);
            if (constellationMotion && HasPurchaseFeedback && feedbackAge > FrontierArrival)
                AddFrontierArrival(helper);
        }

        private static float FlowPhase(Vector2 start) => Mathf.Repeat(start.x * 0.0137f + start.y * 0.0219f, 1f);

        private void AddAmbientFlow(VertexHelper helper, in EdgePath path, float stroke, Color tint, bool constellationMotion)
        {
            Vector2 source = constellationMotion ? path.Start + center : path.Start;
            float distance = FlowPhase(source);
            float half = Mathf.Max(2.2f, stroke * 1.6f);
            bool returns = path.Bidirectional && path.Invested;
            float mode = returns ? 4f : path.Invested ? 2f : 3f;
            if (constellationMotion)
            {
                half = Mathf.Max(5.4f, stroke * 2.9f);
                mode = 5f;
                Color light = palette.WarmSignal;
                light.a = tint.a;
                tint = light;
            }
            else
            {
                tint = Color.Lerp(tint, Color.white, path.Invested ? 0.45f : 0.12f);
                tint.a *= path.Invested ? 0.82f : 0.34f;
            }

            for (int i = 0; i < CurveSteps; i++)
            {
                float next = returns || constellationMotion
                    ? distance
                    : distance + Vector2.Distance(points[i], points[i + 1]) / 110f;
                AddFlowSegment(helper, i, half, tint,
                    new Vector4(distance, 0f, i / (float)CurveSteps, mode),
                    new Vector4(next, 0f, (i + 1) / (float)CurveSteps, mode));
                distance = next;
            }
        }

        private ConnectionFlow ResolveConstellationFlow(in EdgePath path, bool purchasing, bool focusingChart)
        {
            bool becameReachable = purchasing && path.SourceId == feedbackNode && path.TargetId == purchaseLead;
            bool focusingSource = focusingChart && path.SourceId == focusNode;
            bool focusingDestination = focusingChart && path.TargetId == focusNode;
            var state = !path.Live ? ConnectionState.Locked : path.Invested ? ConnectionState.Learned : ConnectionState.Reachable;
            var interaction = purchasing ? ConnectionInteraction.Confirmed
                : focusingChart ? ConnectionInteraction.Focus
                : ConnectionInteraction.Idle;
            var endpoint = focusingSource ? ConnectionEnd.Source
                : focusingDestination ? ConnectionEnd.Destination
                : ConnectionEnd.None;
            var flow = options.FlowPreset.Resolve(state, path.Bidirectional, interaction, endpoint, becameReachable);
            return flow == ConnectionFlow.Forward && (purchasing || !path.Bidirectional) ? flow : ConnectionFlow.None;
        }

        private float SecondaryUnlockLight(in EdgePath path)
        {
            if (!path.Live || path.Invested || path.SourceId != feedbackNode ||
                path.TargetId == purchaseLead || !openedByPurchase.Contains(path.TargetId))
            {
                return 0f;
            }
            float phase = (feedbackAge - BranchLightStart) / BranchLightDuration;
            return phase > 0f && phase < 1f ? Mathf.Sin(phase * Mathf.PI) * 0.35f : 0f;
        }

        private void AddFlowSegment(VertexHelper helper, int i, float half, Color tint, Vector4 from, Vector4 to)
        {
            int first = helper.currentVertCount;
            helper.AddVert(points[i] + normals[i] * half, tint, from);
            from.y = 1f;
            helper.AddVert(points[i] - normals[i] * half, tint, from);
            to.y = 1f;
            helper.AddVert(points[i + 1] - normals[i + 1] * half, tint, to);
            to.y = 0f;
            helper.AddVert(points[i + 1] + normals[i + 1] * half, tint, to);
            helper.AddTriangle(first, first + 1, first + 2);
            helper.AddTriangle(first + 2, first + 3, first);
        }

        private void AddPurchaseSignal(VertexHelper helper, in EdgePath path, float stroke, ConnectionFlow flow, bool constellationMotion)
        {
            if (!constellationMotion)
            {
                if (path.Feeds(feedbackNode))
                    AddPulse(helper, feedbackAge / 0.68f, path.SourceId == feedbackNode, 0.16f, stroke * 1.05f, palette.WarmSignal);
                return;
            }
            if (flow != ConnectionFlow.Forward) return;
            float progress = (feedbackAge - ClusterDepartureTime) / (ClusterSignalEnd - ClusterDepartureTime);
            Color glow = palette.ReachableSignal;
            glow.a *= 0.38f;
            AddPulse(helper, progress, false, 0.34f, stroke * 3.2f, glow);
            AddPulse(helper, progress, false, ClusterPulseSpan, stroke * 1.45f, palette.ReachableSignal);
            AddPulse(helper, progress, false, 0.08f, stroke * 0.72f, new Color(0.92f, 1f, 0.98f, 0.96f));
        }

        private void AddFrontierArrival(VertexHelper helper)
        {
            float phase = (feedbackAge - FrontierArrival) / FrontierFlashDuration;
            if (phase >= 1f) return;
            for (int i = 0; i < paths.Count; i++)
            {
                var path = paths[i];
                if (ResolveConstellationFlow(path, true, false) != ConnectionFlow.Forward ||
                    !nodeFrames.TryGetValue(path.TargetId, out var node))
                {
                    continue;
                }
                Color light = palette.ReachableSignal;
                float env = Mathf.Sin(phase * Mathf.PI);
                light.a = env * 0.68f;
                Vector2 incoming = path.Control - path.Tip;
                float angle = Mathf.Atan2(incoming.y, incoming.x) * Mathf.Rad2Deg;
                float sweep = Mathf.Lerp(15f, 46f, phase);
                AddRankArc(helper, node, angle - sweep, angle + sweep, 2.6f * node.Scale, light, 4.5f);

                Color ripple = palette.ReachableSignal;
                ripple.a = (1f - phase) * 0.38f;
                float rippleOutset = Mathf.Lerp(3.5f, 17f, 1f - (1f - phase) * (1f - phase));
                AddRankArc(helper, node, angle - sweep * 1.35f, angle + sweep * 1.35f, 1.5f * node.Scale, ripple, rippleOutset);

                Vector2 impactPoint = NodeArcPoint(node, angle, 5.5f);
                AddGlint(helper, impactPoint, env * 7.5f * node.Scale, new Color(0.90f, 1f, 0.98f, env * 0.85f));
                return;
            }
        }

        private void AddPulse(VertexHelper helper, float progress, bool reverse, float span, float half, Color light)
        {
            if (progress < 0f || progress > 1f) return;
            float head = Mathf.Lerp(-span, 1f + span, progress);
            if (reverse) head = 1f - head;
            for (int i = 0; i < CurveSteps; i++)
            {
                float a = Mathf.Clamp01(1f - Mathf.Abs(i / (float)CurveSteps - head) / span);
                float b = Mathf.Clamp01(1f - Mathf.Abs((i + 1) / (float)CurveSteps - head) / span);
                if (a == 0f && b == 0f) continue;
                Color first = light;
                first.a *= a;
                Color last = light;
                last.a *= b;
                Quad(helper,
                    points[i] + normals[i] * half,
                    points[i] - normals[i] * half,
                    points[i + 1] - normals[i + 1] * half,
                    points[i + 1] + normals[i + 1] * half,
                    first, first, last, last);
            }
        }

        private void AddPurchaseArrival(VertexHelper helper, bool constellationMotion)
        {
            if (options.SuppressPurchaseArrival || !options.DisplayMode || !HasPurchaseFeedback ||
                !nodeFrames.TryGetValue(feedbackNode, out var node))
            {
                return;
            }

            float age = feedbackAge;
            if (!constellationMotion)
            {
                for (int i = 0; i < paths.Count; i++)
                    if (paths[i].Feeds(feedbackNode)) { age -= 0.48f; break; }
            }
            if (age < 0f) return;

            float phase = Mathf.Clamp01(age / (constellationMotion ? 0.62f : 0.57f));
            if (phase >= 1f) return;
            float eased = 1f - (1f - phase) * (1f - phase);
            float opacity = Mathf.Sin(phase * Mathf.PI) * (constellationMotion ? 0.96f : 0.65f);
            float offset = Mathf.Lerp(3f, constellationMotion ? 17f : 9f, eased) * node.Scale;
            Color tint = feedbackMastered ? palette.MasterySignal : palette.WarmSignal;
            tint.a = opacity;

            Vector2 previous = Vector2.zero;
            for (int part = 0; part <= 48; part++)
            {
                float angle = part * (Mathf.PI * 2f / 48f);
                var direction = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                Vector2 point = node.Position + direction * (NodeGraphGeometry.BoundaryDistance(node.Shape, node.Size, node.Scale, direction) + offset);
                if (part > 0 && (!constellationMotion || (part - 1) % 12 < 9))
                    AddStroke(helper, previous, point, (constellationMotion ? (feedbackMastered ? 3.0f : 2.5f) : 1.6f) * node.Scale, tint);
                previous = point;
            }

            if (constellationMotion)
            {
                float echoPhase = Mathf.Clamp01(age / 0.48f);
                if (echoPhase < 1f)
                {
                    float echoEase = 1f - (1f - echoPhase) * (1f - echoPhase);
                    float echoOffset = Mathf.Lerp(2f, feedbackMastered ? 34f : 26f, echoEase) * node.Scale;
                    Color echoTint = feedbackMastered ? palette.MasterySignal : palette.ReachableSignal;
                    echoTint.a = (1f - echoPhase) * 0.48f;
                    Vector2 prevEcho = Vector2.zero;
                    for (int part = 0; part <= 36; part++)
                    {
                        float angle = part * (Mathf.PI * 2f / 36f);
                        var dir = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                        Vector2 pt = node.Position + dir * (NodeGraphGeometry.BoundaryDistance(node.Shape, node.Size, node.Scale, dir) + echoOffset);
                        if (part > 0) AddStroke(helper, prevEcho, pt, 1.35f * node.Scale, echoTint);
                        prevEcho = pt;
                    }
                }
                Vector2 upperRight = new(0.6f, 0.8f);
                Vector2 point = node.Position + upperRight * (NodeGraphGeometry.BoundaryDistance(node.Shape, node.Size, node.Scale, upperRight) + offset);
                float radius = opacity * (feedbackMastered ? 13f : 10.5f) * node.Scale;
                Color shine = feedbackMastered ? palette.MasterySignal : palette.WarmSignal;
                shine.a *= opacity;
                AddGlint(helper, point, radius, shine);
                if (feedbackMastered)
                {
                    Vector2 lowerLeft = new(-0.6f, -0.8f);
                    Vector2 mirror = node.Position + lowerLeft * (NodeGraphGeometry.BoundaryDistance(node.Shape, node.Size, node.Scale, lowerLeft) + offset);
                    AddGlint(helper, mirror, radius * 0.78f, shine);
                }
            }
        }

        private void AddNodeAmbientRings(VertexHelper helper, bool focusingChart)
        {
            foreach (var pair in nodeFrames)
            {
                string id = pair.Key;
                var node = pair.Value;
                bool isMastered = masteredNodes.Contains(id);
                bool isAffordable = !isMastered && affordableNodes.Contains(id);
                if (!isMastered && !isAffordable) continue;

                float dim = focusingChart && id != focusNode ? Mathf.Lerp(1f, 0.45f, focusBlend) : 1f;
                float phase = FlowPhase(node.Position + center);
                Color tint = isMastered ? palette.MasterySignal : palette.ReachableSignal;
                tint.a = (isMastered ? 0.72f : 0.62f) * dim;
                float outset = (isMastered ? 5.2f : 4.4f) * node.Scale;
                float halfWidth = (isMastered ? 3.8f : 4.2f) * node.Scale;
                AddAmbientNodeRingStrip(helper, node, outset, halfWidth, tint, phase, isMastered ? 13f : 12f);
            }
        }

        private static void AddAmbientNodeRingStrip(VertexHelper helper, in NodeFrame node,
            float outset, float halfWidth, Color tint, float phase, float mode)
        {
            const int segments = 32;
            Vector2 prevInner = Vector2.zero;
            Vector2 prevOuter = Vector2.zero;
            for (int i = 0; i <= segments; i++)
            {
                float progress = i / (float)segments;
                float rad = progress * Mathf.PI * 2f;
                var dir = new Vector2(Mathf.Cos(rad), Mathf.Sin(rad));
                float radius = NodeGraphGeometry.BoundaryDistance(node.Shape, node.Size, node.Scale, dir) + outset;
                Vector2 inner = node.Position + dir * Mathf.Max(2f, radius - halfWidth);
                Vector2 outer = node.Position + dir * (radius + halfWidth);
                if (i > 0)
                {
                    float prevProgress = (i - 1) / (float)segments;
                    int first = helper.currentVertCount;
                    helper.AddVert(prevOuter, tint, new Vector4(phase, 0f, prevProgress, mode));
                    helper.AddVert(prevInner, tint, new Vector4(phase, 1f, prevProgress, mode));
                    helper.AddVert(inner, tint, new Vector4(phase, 1f, progress, mode));
                    helper.AddVert(outer, tint, new Vector4(phase, 0f, progress, mode));
                    helper.AddTriangle(first, first + 1, first + 2);
                    helper.AddTriangle(first + 2, first + 3, first);
                }
                prevInner = inner;
                prevOuter = outer;
            }
        }

        private void AddFocusReticle(VertexHelper helper)
        {
            if (!nodeFrames.TryGetValue(focusNode, out var node)) return;
            float eased = 1f - (1f - focusBlend) * (1f - focusBlend);
            float outset = Mathf.Lerp(26f, 13.5f, eased);
            Color reticle = masteredNodes.Contains(focusNode) ? palette.MasterySignal
                : RankOf(focusNode) > 0 ? palette.WarmSignal
                : reachableNodes.Contains(focusNode) ? palette.ReachableSignal
                : palette.MissingPrereqSignal;
            reticle.a = 0.94f * focusBlend;
            float stroke = 2.4f * node.Scale;

            for (int corner = 0; corner < 4; corner++)
            {
                float centerDeg = 45f + corner * 90f;
                float halfSpan = Mathf.Lerp(12f, 22f, eased);
                AddRankArc(helper, node, centerDeg - halfSpan, centerDeg + halfSpan, stroke, reticle, outset);
            }

            Color tickColor = reticle;
            tickColor.a = 0.70f * focusBlend;
            for (int c = 0; c < 4; c++)
            {
                float rad = c * (Mathf.PI * 0.5f);
                var dir = new Vector2(Mathf.Cos(rad), Mathf.Sin(rad));
                float r0 = NodeGraphGeometry.BoundaryDistance(node.Shape, node.Size, node.Scale, dir) + (outset + 3f) * node.Scale;
                float r1 = r0 + 6.5f * node.Scale;
                AddStroke(helper, node.Position + dir * r0, node.Position + dir * r1, 1.6f * node.Scale, tickColor);
            }
        }

        private static void AddDiamondBead(VertexHelper helper, Vector2 centerPoint, float radius, Color color)
        {
            Quad(helper,
                centerPoint + Vector2.up * radius,
                centerPoint + Vector2.right * radius,
                centerPoint + Vector2.down * radius,
                centerPoint + Vector2.left * radius,
                color, color, color, color);
        }

        private static void AddGlint(VertexHelper helper, Vector2 point, float radius, Color color)
        {
            Vector2 tip = Vector2.up * radius;
            for (int quadrant = 0; quadrant < 4; ++quadrant)
            {
                var next = new Vector2(tip.y, -tip.x);
                Quad(helper, point, point + tip, point + (tip + next) * 0.18f, point + next, color, color, color, color);
                tip = next;
            }
        }

        private static void AddRankArc(VertexHelper helper, in NodeFrame rank, float first, float last, float stroke,
            Color tint, float outset = 10f)
        {
            Vector2 previous = NodeArcPoint(rank, first, outset);
            for (int part = 1; part <= RankArcSteps; part++)
            {
                Vector2 next = NodeArcPoint(rank, Mathf.Lerp(first, last, part / (float)RankArcSteps), outset);
                AddStroke(helper, previous, next, stroke, tint, 0.35f);
                previous = next;
            }
        }

        private void AddRankSignals(VertexHelper helper, in NodeFrame rank, float first, float last,
            float stroke, float opacity, bool focusingChart)
        {
            var tint = new Color(1f, 0.94f, 0.79f, 0.46f * opacity);
            Vector2 alongTick = NodeArcPoint(rank, last, 10f) - NodeArcPoint(rank, first, 10f);
            for (int i = 0; i < paths.Count; i++)
            {
                var path = paths[i];
                if (path.TargetId != rank.Id ||
                    ResolveConstellationFlow(path, false, focusingChart) != ConnectionFlow.Forward)
                {
                    continue;
                }
                Vector2 travel = path.Tip - path.Control;
                bool reverse = Vector2.Dot(alongTick, travel) < 0f;
                var signal = new Vector4(FlowPhase(path.Start + center), 0f, 1f, 8f);
                AddRankSignalStrip(helper, rank, first, last, stroke * 0.44f, tint, signal, reverse);
            }
        }

        private static void AddRankSignalStrip(VertexHelper helper, in NodeFrame rank,
            float first, float last, float halfWidth, Color tint, Vector4 signal, bool reverse)
        {
            Vector2 previous = NodeArcPoint(rank, first, 10f);
            signal.y = reverse ? 1f : 0f;
            for (int part = 1; part <= RankArcSteps; part++)
            {
                float along = part / (float)RankArcSteps;
                Vector2 next = NodeArcPoint(rank, Mathf.Lerp(first, last, along), 10f);
                Vector2 direction = (next - previous).normalized;
                var side = new Vector2(-direction.y, direction.x) * halfWidth;
                int index = helper.currentVertCount;
                helper.AddVert(previous + side, tint, signal);
                helper.AddVert(previous - side, tint, signal);
                signal.y = reverse ? 1f - along : along;
                helper.AddVert(next - side, tint, signal);
                helper.AddVert(next + side, tint, signal);
                helper.AddTriangle(index, index + 1, index + 2);
                helper.AddTriangle(index + 2, index + 3, index);
                previous = next;
            }
        }

        private static Vector2 NodeArcPoint(in NodeFrame rank, float angle, float outset)
        {
            float radians = angle * Mathf.Deg2Rad;
            Vector2 direction = new(Mathf.Cos(radians), Mathf.Sin(radians));
            return rank.Position + direction * (NodeGraphGeometry.BoundaryDistance(rank.Shape, rank.Size, rank.Scale, direction) + outset * rank.Scale);
        }

        private static void AddArrow(VertexHelper helper, Vector2 tip, Vector2 direction, float length, float stroke, Color tint)
        {
            Vector2 side = new(-direction.y, direction.x);
            Vector2 basePoint = tip - direction * length;
            AddStroke(helper, basePoint + side * (length * 0.48f), tip, stroke, tint);
            AddStroke(helper, basePoint - side * (length * 0.48f), tip, stroke, tint);
        }

        private static void AddStroke(VertexHelper helper, Vector2 from, Vector2 to, float stroke, Color tint, float featherWidth = 0.7f)
        {
            Vector2 delta = to - from;
            if (delta.sqrMagnitude < 1e-6f) return;
            Vector2 tangent = delta.normalized;
            Vector2 normal = new(-tangent.y, tangent.x);
            Vector2 edge = normal * (stroke * 0.5f);
            Vector2 feather = normal * featherWidth;
            Quad(helper, from + edge, from - edge, to - edge, to + edge, tint, tint, tint, tint);
            Color clear = tint;
            clear.a = 0f;
            Quad(helper, from + edge + feather, from + edge, to + edge, to + edge + feather, clear, tint, tint, clear);
            Quad(helper, from - edge, from - edge - feather, to - edge - feather, to - edge, tint, clear, clear, tint);
        }

        private void AddStrip(VertexHelper helper, float left, float right, Color leftColor, Color rightColor)
        {
            for (int i = 0; i < CurveSteps; i++)
            {
                Quad(helper,
                    points[i] + normals[i] * left,
                    points[i] + normals[i] * right,
                    points[i + 1] + normals[i + 1] * right,
                    points[i + 1] + normals[i + 1] * left,
                    leftColor, rightColor, rightColor, leftColor);
            }
        }

        private static void Quad(VertexHelper h, Vector2 a, Vector2 b, Vector2 c, Vector2 d,
            Color ca, Color cb, Color cc, Color cd)
        {
            int start = h.currentVertCount;
            // w=1 marks flat rail/rank geometry; w=0 remains reserved for textured node frames.
            var uv = new Vector4(0.5f, 0.5f, 0f, 1f);
            h.AddVert(a, ca, uv);
            h.AddVert(b, cb, uv);
            h.AddVert(c, cc, uv);
            h.AddVert(d, cd, uv);
            h.AddTriangle(start, start + 1, start + 2);
            h.AddTriangle(start + 2, start + 3, start);
        }
    }
}
