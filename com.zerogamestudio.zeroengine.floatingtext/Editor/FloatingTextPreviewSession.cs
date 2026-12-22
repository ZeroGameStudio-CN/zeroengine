using System;
using System.Collections.Generic;
using UnityEngine;
using ZeroEngine.GameFeel;

namespace ZeroEngine.FloatingText.Editor
{
    /// <summary>
    /// Deterministic preview scenarios driven through the real pipeline, layout and renderer. Scrubbing replays
    /// the scenario from zero in fixed steps, so any frame can be inspected exactly.
    /// </summary>
    public sealed class FloatingTextPreviewSession : IDisposable
    {
        public enum Scenario { Number, Critical, Accumulate, Text, MixedBurst, RapidStream, RightEdge }

        private sealed class Target { }

        private const double Step = 1d / 60d;
        private readonly FloatingTextRenderer renderer = new(32, 128);
        private readonly FloatingTextLayoutSettings layoutSettings = new() { Mode = FloatingTextLayoutMode.Scatter, ScatterAssist = true, MaxPerGroup = 12 };
        private readonly FloatingTextPipeline<object, FloatingTextMergeStyle, long, FloatingTextRequest> pipeline;
        private readonly Target target = new();
        private readonly List<(double time, int index)> schedule = new();
        private double simulated = -1d;
        private int nextEvent;

        public Scenario Current { get; private set; } = Scenario.RapidStream;
        public FloatingTextLayoutMode LayoutMode
        {
            get => layoutSettings.Mode;
            set { if (layoutSettings.Mode != value) { layoutSettings.Mode = value; Reset(); } }
        }
        public double Duration { get; private set; } = 1.6d;
        public FloatingTextRenderer Renderer => renderer;

        public FloatingTextPreviewSession()
        {
            pipeline = new FloatingTextPipeline<object, FloatingTextMergeStyle, long, FloatingTextRequest>(renderer, layoutSettings,
                _ => 0L, (_, _) => true, 128);
        }

        public void Select(Scenario scenario, FloatingTextStyle style)
        {
            Current = scenario;
            schedule.Clear();
            switch (scenario)
            {
                case Scenario.Accumulate:
                    for (int i = 0; i < 8; i++) schedule.Add((i * .05, i));
                    break;
                case Scenario.MixedBurst:
                case Scenario.RightEdge:
                    for (int i = 0; i < 6; i++) schedule.Add((i * .03, i));
                    break;
                case Scenario.RapidStream:
                    for (int i = 0; i < 20; i++) schedule.Add((i * .06, i));
                    break;
                default:
                    schedule.Add((0d, 0));
                    break;
            }
            float life = style ? style.Lifetime + style.LeaveDuration : 1.2f;
            Duration = Math.Max(.5d, schedule[schedule.Count - 1].time + life + .2d);
            Reset();
        }

        private void Reset()
        {
            pipeline.Clear();
            renderer.Clear();
            simulated = -1d;
            nextEvent = 0;
        }

        /// <summary>Advances (or replays) the scenario to <paramref name="time"/>.</summary>
        public void SimulateTo(double time, FloatingTextStyle style, Camera camera)
        {
            renderer.Camera = camera;
            if (time < simulated) Reset();
            if (simulated < 0d) simulated = 0d - Step;
            while (simulated + Step <= time + 1e-9)
            {
                simulated += Step;
                renderer.SetClock(simulated, simulated);
                while (nextEvent < schedule.Count && schedule[nextEvent].time <= simulated + 1e-9)
                    Emit(schedule[nextEvent++].index, style, camera);
                var rect = camera.pixelRect;
                pipeline.Tick(simulated, simulated, FloatingTextScreen.FromViewport(rect.width, rect.height, 12f, rect.height));
            }
            renderer.SetClock(time, time);
        }

        private void Emit(int index, FloatingTextStyle style, Camera camera)
        {
            if (!style) return;
            var origin = Vector3.zero;
            if (Current == Scenario.RightEdge && camera)
                origin = camera.ViewportToWorldPoint(new Vector3(.92f, .35f, -camera.transform.position.z));
            var request = FloatingTextRequest.Number(style, origin);
            request.Seed = (uint)(index * 2654435761u + 17u);
            var key = new FloatingTextLayoutKey(1);
            switch (Current)
            {
                case Scenario.Critical:
                    request.Scale = 1.85f;
                    request.HasColor = true; request.Color = new Color32(255, 214, 64, 255);
                    pipeline.SubmitNumber(target, new FloatingTextMergeStyle(0, 1),
                        new FeedbackNumberContext(FeedbackNumberMode.Individual, 1, 1, 1), 4823917, simulated, .15, 0d,
                        false, request, new FloatingTextLayoutKey(1, priority: 2, isProtected: true));
                    break;
                case Scenario.Accumulate:
                    pipeline.SubmitNumber(target, new FloatingTextMergeStyle(0),
                        new FeedbackNumberContext(FeedbackNumberMode.Accumulate, 1, 1, 1), 1250 + index * 37, simulated, .6, .1,
                        false, request, key);
                    break;
                case Scenario.Text:
                    request.Content = FloatingTextContent.Text;
                    request.Text = "报时就绪 Ready";
                    pipeline.SubmitText(request, key, simulated);
                    break;
                case Scenario.MixedBurst:
                case Scenario.RapidStream:
                case Scenario.RightEdge:
                {
                    var colors = new[]
                    {
                        new Color32(255, 255, 255, 255), new Color32(80, 230, 255, 255), new Color32(255, 120, 220, 255),
                        new Color32(255, 214, 64, 255), new Color32(160, 255, 120, 255), new Color32(255, 90, 70, 255),
                    };
                    request.HasColor = true; request.Color = colors[index % colors.Length];
                    bool crit = index % 5 == 4 || (Current != Scenario.RapidStream && index % 3 == 2);
                    if (crit) request.Scale = 1.85f;
                    var itemKey = new FloatingTextLayoutKey(1, priority: crit ? 2 : 0, isProtected: crit);
                    pipeline.SubmitNumber(target, new FloatingTextMergeStyle(0, index),
                        new FeedbackNumberContext(FeedbackNumberMode.Individual, 1, 1, 1), 1182971 + index * 731913, simulated,
                        .15, 0d, false, request, itemKey);
                    break;
                }
                default:
                    pipeline.SubmitNumber(target, new FloatingTextMergeStyle(0),
                        new FeedbackNumberContext(FeedbackNumberMode.Individual, 1, 1, 1), 1568805, simulated, .15, 0d,
                        false, request, key);
                    break;
            }
        }

        public void Dispose()
        {
            pipeline.Clear();
            renderer.Dispose();
        }
    }
}
