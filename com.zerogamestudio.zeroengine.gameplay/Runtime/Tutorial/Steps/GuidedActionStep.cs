using System;
using System.Collections.Generic;
using UnityEngine;
using ZeroEngine.Tutorial.Guidance;
using ZeroEngine.Tutorial.Presentation;

namespace ZeroEngine.Tutorial
{
    /// <summary>Follow live controls until the game reports an action result, even if the controls are already gone.</summary>
    [Serializable]
    public sealed class GuidedActionStep : TutorialStep
    {
        public TutorialActionSO Action;
        [Tooltip("只接受此值，留空接受任意值。也传给动态目标查找器。")]
        public string ExpectedValue;
        [Tooltip("仅此节点覆盖提示，留空沿用操作内的逐目标提示。")]
        public string PromptOverride;
        [Min(0)] public float Timeout;
        [NonSerialized] private IDisposable subscription, lease;
        [NonSerialized] private GameObject anchor;
        [NonSerialized] private TutorialFocusView view;
        [NonSerialized] private ITutorialPresentation card;
        [NonSerialized] private Func<IReadOnlyList<RectTransform>> previous, exclusions;
        [NonSerialized] private bool done, retry;
        [NonSerialized] private int revision;

        public override string StepType => "GuidedAction";
        public override bool SupportsAutomaticCompletion => false;
        internal bool RetryRequested => retry;
        public override string GetDisplayText() => !string.IsNullOrEmpty(Description) ? Description :
            Action ? Action.DisplayName : StepType;
        public override bool Validate(out string error)
        {
            if (!Action) { error = "Select a tutorial action."; return false; }
            if (Timeout < 0) { error = "The action timeout cannot be negative."; return false; }
            if (!Action.Validate(out error)) return false;
            if (!string.IsNullOrEmpty(ExpectedValue) && Action.Options?.Count > 0 &&
                !Action.Options.Exists(option => option.Value == ExpectedValue))
            {
                error = "The selected value is missing from the action options.";
                return false;
            }
            return true;
        }

        public override void OnEnter(TutorialContext ctx)
        {
            if (ctx.CurrentStep != this)
                throw new InvalidOperationException("Guided actions must be top-level sequence steps.");
            done = retry = false;
            subscription = ctx.Focus.Signals.Subscribe(Receive);
            Refresh(ctx);
        }

        private void Receive(string key, string value)
        {
            if (done || retry) return;
            if (!string.IsNullOrEmpty(Action.RetryEvent) && key == Action.RetryEvent) retry = true;
            else if (key == Action.EventKey && (string.IsNullOrEmpty(ExpectedValue) || value == ExpectedValue)) done = true;
        }

        public override void OnUpdate(TutorialContext ctx)
        {
            if (ctx.Focus.IsValid != null && !ctx.Focus.IsValid()) { ctx.Cancel(); return; }
            if (done || retry) return;
            if (Timeout > 0 && ctx.StepElapsedTime >= Timeout) { ctx.Fail("No action result for " + Action.EventKey); return; }
            Refresh(ctx);
            if (!view) return;
            view.Tick();
            card?.Tick(true);
            if (view.Result == TutorialFocusResult.Failed) ctx.Fail(view.Error);
            else if (card?.Result == TutorialPresentationResult.Failed) ctx.Fail(card.Error);
            else if (view.Result == TutorialFocusResult.Cancelled || card?.Result == TutorialPresentationResult.Cancelled) ctx.Cancel();
        }

        public override bool IsCompleted(TutorialContext ctx) => done;

        private void Refresh(TutorialContext ctx)
        {
            foreach (var hint in Action.Hints)
            {
                var candidate = ctx.Actions.ResolveTarget != null
                    ? ctx.Actions.ResolveTarget(hint.TargetId, ExpectedValue) : ctx.Focus.Targets.Find(hint.TargetId);
                if (!candidate || !candidate.activeInHierarchy) continue;
                if (candidate == anchor && hint.TargetId == ctx.Actions.VisibleTargetId && revision == ctx.Actions.Revision) return;
                ClearCue(ctx);
                ShowCue(ctx, hint, candidate);
                return;
            }
            // During another turn, a transition or action playback there may be no usable controls.
            ClearCue(ctx);
        }

        private void ShowCue(TutorialContext ctx, TutorialActionSO.Hint hint, GameObject candidate)
        {
            var surface = ctx.FocusView ? ctx.FocusView : TutorialUIManager.Instance.GetFocusView();
            if (surface.IsActive) throw new InvalidOperationException("The focus view is busy.");
            if (ctx.Focus.Targets.Find(hint.TargetId) != candidate)
                lease = ctx.Focus.Targets.Register(hint.TargetId, candidate);
            anchor = candidate;
            ctx.Actions.VisibleTargetId = hint.TargetId;
            revision = ctx.Actions.Revision;
            bool ui = candidate.transform is RectTransform;
            var request = new TutorialFocusRequest
            {
                Interaction = TutorialInteraction.Signal,
                CompletionEvent = Action.EventKey,
                CompletionValue = ExpectedValue,
                CanSkip = CanSkip && ctx.CurrentSequence.Skippable && (!ctx.Config || ctx.Config.AllowSkipping),
                BlockOtherInput = false
            };
            request.Targets.Add(new TutorialTargetReference
            {
                Id = hint.TargetId, Kind = ui ? TutorialTargetKind.UI : TutorialTargetKind.World,
                Interactive = false, Padding = ui ? 6f : 12f
            });
            view = surface;
            view.Begin(request, ctx.Focus, ctx.Config ? ctx.Config.FocusStyle : ctx.Actions.Style, result =>
            {
                if (result == TutorialFocusResult.Skipped && ctx.CurrentStep == this) ctx.Manager.SkipCurrentSequence();
            });

            string text = string.IsNullOrWhiteSpace(PromptOverride) ? hint.Prompt : PromptOverride;
            var controls = ctx.Actions.ControlHint?.Invoke(hint.TargetId);
            text = ctx.Actions.ResolveText?.Invoke(text) ?? text;
            if (!string.IsNullOrEmpty(controls)) text += $"<br><size=85%><color=#F6CA82>{controls}</color></size>";
            if (ctx.Presentations.DefaultPlayer == null) ctx.Presentations.DefaultPlayer = TutorialUIManager.Instance.GetPresentationPlayer();
            card = ctx.Presentations.Begin(new TutorialMedia
            {
                Id = string.IsNullOrWhiteSpace(StepId) ? Action.EventKey : StepId, Kind = TutorialMediaKind.Text,
                DialogueLayout = TutorialDialogueLayout.Corner, Advance = TutorialAdvanceMode.Manual,
                Speaker = $"<size=75%><color=#F6CA82>{ctx.CurrentStepIndex + 1} / {ctx.CurrentSequence.StepCount}</color></size>",
                Text = text, TypewriterSpeed = 0, CanSkip = false
            }, ctx, false);
            if (card.VisibleContent != null && card.VisibleContent.Count > 0)
                card.VisibleContent[0].sizeDelta = ctx.Actions.CardSize;
            previous = ctx.Focus.VisibleExclusions;
            ctx.Focus.VisibleExclusions = exclusions = () => card.VisibleContent;
            card.Tick(true);
        }

        private void ClearCue(TutorialContext ctx)
        {
            if (exclusions != null && ReferenceEquals(ctx.Focus.VisibleExclusions, exclusions))
                ctx.Focus.VisibleExclusions = previous;
            previous = exclusions = null;
            card?.Dispose();
            card = null;
            if (view) view.Cancel();
            view = null;
            lease?.Dispose();
            lease = null;
            anchor = null;
            ctx.Actions.VisibleTargetId = null;
        }

        public override void OnExit(TutorialContext ctx)
        {
            subscription?.Dispose();
            subscription = null;
            ClearCue(ctx);
        }
    }
}
