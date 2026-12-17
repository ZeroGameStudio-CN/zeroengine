using System;
using System.Collections.Generic;

namespace ZeroEngine.Multiplayer.Presentation
{
    public enum MultiplayerRescueMode
    {
        None,
        LocalDowned,
        RescuingTeammate,
        BeingRescued
    }

    public readonly struct MultiplayerRescueSnapshot
    {
        public MultiplayerRescueSnapshot(
            MultiplayerRescueMode mode,
            float progressNormalized,
            string partnerLabel = "")
        {
            Mode = mode;
            ProgressNormalized = progressNormalized < 0f ? 0f : (progressNormalized > 1f ? 1f : progressNormalized);
            PartnerLabel = partnerLabel ?? string.Empty;
        }

        public MultiplayerRescueMode Mode { get; }
        public float ProgressNormalized { get; }
        public string PartnerLabel { get; }
        public bool IsActive => Mode != MultiplayerRescueMode.None;
    }

    public readonly struct MultiplayerChoiceOption
    {
        public MultiplayerChoiceOption(int index, string labelKey, bool selectable = true)
        {
            Index = index;
            LabelKey = labelKey ?? string.Empty;
            Selectable = selectable;
        }

        public int Index { get; }
        public string LabelKey { get; }
        public bool Selectable { get; }
    }

    public readonly struct MultiplayerRunHudSnapshot
    {
        public MultiplayerRunHudSnapshot(
            bool isVisible,
            string phaseLabelKey,
            int encounterIndex,
            int encounterCount,
            uint revision,
            string statusKey,
            bool isChoosing,
            bool localChoiceCommitted,
            IReadOnlyList<MultiplayerChoiceOption> choices = null)
        {
            IsVisible = isVisible;
            PhaseLabelKey = phaseLabelKey ?? string.Empty;
            EncounterIndex = encounterIndex < 0 ? 0 : encounterIndex;
            EncounterCount = encounterCount < 0 ? 0 : encounterCount;
            Revision = revision;
            StatusKey = statusKey ?? string.Empty;
            IsChoosing = isChoosing;
            LocalChoiceCommitted = localChoiceCommitted;
            Choices = choices ?? Array.Empty<MultiplayerChoiceOption>();
        }

        public bool IsVisible { get; }
        public string PhaseLabelKey { get; }
        public int EncounterIndex { get; }
        public int EncounterCount { get; }
        public uint Revision { get; }
        public string StatusKey { get; }
        public bool IsChoosing { get; }
        public bool LocalChoiceCommitted { get; }
        public IReadOnlyList<MultiplayerChoiceOption> Choices { get; }
    }

    /// <summary>
    /// Event-driven, UI-agnostic cooperative run HUD ViewModel covering phase, encounter progress,
    /// unanimous choice state, and live rescue/revive progress.
    /// </summary>
    public sealed class MultiplayerRunHudViewModel
    {
        private MultiplayerRunHudSnapshot _snapshot;
        private MultiplayerRescueSnapshot _rescue;
        private string _localOverrideStatusKey = string.Empty;

        public event Action Changed;
        public event Action RescueChanged;

        public MultiplayerRunHudSnapshot Snapshot => _snapshot;
        public MultiplayerRescueSnapshot Rescue => _rescue;
        public bool IsVisible => _snapshot.IsVisible;
        public bool IsRescueVisible => _snapshot.IsVisible && _rescue.IsActive;

        public int DisplayedEncounter =>
            _snapshot.EncounterCount == 0
                ? 0
                : Math.Min(Math.Max(_snapshot.EncounterIndex + 1, 1), _snapshot.EncounterCount);

        public string EffectivePhaseKey =>
            string.IsNullOrWhiteSpace(_snapshot.PhaseLabelKey)
                ? MultiplayerLocalizationKeys.RunTitleDefault
                : _snapshot.PhaseLabelKey;

        public string EffectiveStatusKey =>
            string.IsNullOrWhiteSpace(_localOverrideStatusKey)
                ? _snapshot.StatusKey
                : _localOverrideStatusKey;

        public string ChoiceHintKey =>
            !_snapshot.IsChoosing
                ? string.Empty
                : _snapshot.LocalChoiceCommitted
                    ? MultiplayerLocalizationKeys.RunChoiceWaiting
                    : MultiplayerLocalizationKeys.RunChoicePrompt;

        public string RescueTitleKey => _rescue.Mode switch
        {
            MultiplayerRescueMode.LocalDowned => MultiplayerLocalizationKeys.RunRescueDowned,
            MultiplayerRescueMode.RescuingTeammate => MultiplayerLocalizationKeys.RunRescueAssisting,
            MultiplayerRescueMode.BeingRescued => MultiplayerLocalizationKeys.RunRescueBeingAssisted,
            _ => string.Empty
        };

        public void ApplyRunSnapshot(MultiplayerRunHudSnapshot snapshot)
        {
            _snapshot = snapshot;
            if (!snapshot.IsVisible)
            {
                _localOverrideStatusKey = string.Empty;
            }

            Changed?.Invoke();
        }

        public void ApplyRescue(MultiplayerRescueSnapshot rescue)
        {
            if (_rescue.Mode == rescue.Mode &&
                Math.Abs(_rescue.ProgressNormalized - rescue.ProgressNormalized) < 0.0005f &&
                string.Equals(_rescue.PartnerLabel, rescue.PartnerLabel, StringComparison.Ordinal))
            {
                return;
            }

            _rescue = rescue;
            RescueChanged?.Invoke();
        }

        public void SetLocalStatusOverride(string statusKey)
        {
            string normalized = statusKey ?? string.Empty;
            if (string.Equals(_localOverrideStatusKey, normalized, StringComparison.Ordinal))
            {
                return;
            }

            _localOverrideStatusKey = normalized;
            Changed?.Invoke();
        }
    }
}
