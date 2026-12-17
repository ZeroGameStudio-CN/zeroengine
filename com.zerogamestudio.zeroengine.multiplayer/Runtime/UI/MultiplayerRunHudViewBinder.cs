#if ZE_MULTIPLAYER_HAS_UI
using System;
using System.Collections.Generic;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using ZeroEngine.Multiplayer.Presentation;

namespace ZeroEngine.Multiplayer.UI
{
    /// <summary>
    /// Prefab-driven UGUI binder for <see cref="MultiplayerRunHudViewModel"/>.
    /// Separates run-card text updates from high-frequency rescue bar updates.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class MultiplayerRunHudViewBinder : MonoBehaviour
    {
        [Header("Run Card")]
        [SerializeField] private GameObject cardRoot;
        [SerializeField] private TMP_Text phaseText;
        [SerializeField] private TMP_Text progressText;
        [SerializeField] private TMP_Text statusText;
        [SerializeField] private TMP_Text choiceHintText;
        [SerializeField] private Button openLobbyButton;
        [SerializeField] private Button[] choiceButtons = Array.Empty<Button>();

        [Header("Rescue Banner")]
        [SerializeField] private GameObject rescueRoot;
        [SerializeField] private TMP_Text rescueTitleText;
        [SerializeField] private TMP_Text rescuePercentText;
        [SerializeField] private Image rescueFillImage;

        private MultiplayerRunHudViewModel _viewModel;
        private IMultiplayerTextResolver _textResolver = DelegateMultiplayerTextResolver.Identity;
        private Action<int> _onSelectChoice;
        private Action _onOpenLobby;
        private bool _listenersBound;

        public void Bind(
            MultiplayerRunHudViewModel viewModel,
            Action<int> onSelectChoice = null,
            Action onOpenLobby = null,
            IMultiplayerTextResolver textResolver = null)
        {
            Unbind();

            _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
            _onSelectChoice = onSelectChoice;
            _onOpenLobby = onOpenLobby;
            _textResolver = textResolver ?? DelegateMultiplayerTextResolver.Identity;

            BindListeners();
            _viewModel.Changed += RefreshRunCard;
            _viewModel.RescueChanged += RefreshRescueBanner;
            RefreshRunCard();
            RefreshRescueBanner();
        }

        public void Unbind()
        {
            if (_viewModel != null)
            {
                _viewModel.Changed -= RefreshRunCard;
                _viewModel.RescueChanged -= RefreshRescueBanner;
                _viewModel = null;
            }

            _onSelectChoice = null;
            _onOpenLobby = null;
            UnbindListeners();
        }

        private void OnDestroy()
        {
            Unbind();
        }

        private void BindListeners()
        {
            if (_listenersBound)
            {
                return;
            }

            _listenersBound = true;
            if (openLobbyButton != null)
            {
                openLobbyButton.onClick.AddListener(HandleOpenLobbyClicked);
            }

            for (int i = 0; i < choiceButtons.Length; i++)
            {
                Button button = choiceButtons[i];
                if (button == null)
                {
                    continue;
                }

                int captured = i;
                button.onClick.AddListener(() => _onSelectChoice?.Invoke(captured));
            }
        }

        private void UnbindListeners()
        {
            if (!_listenersBound)
            {
                return;
            }

            _listenersBound = false;
            if (openLobbyButton != null)
            {
                openLobbyButton.onClick.RemoveListener(HandleOpenLobbyClicked);
            }

            for (int i = 0; i < choiceButtons.Length; i++)
            {
                if (choiceButtons[i] != null)
                {
                    choiceButtons[i].onClick.RemoveAllListeners();
                }
            }
        }

        private void HandleOpenLobbyClicked() => _onOpenLobby?.Invoke();

        private void RefreshRunCard()
        {
            if (_viewModel == null)
            {
                return;
            }

            if (cardRoot != null)
            {
                cardRoot.SetActive(_viewModel.IsVisible);
            }

            if (!_viewModel.IsVisible)
            {
                RefreshRescueBanner();
                return;
            }

            MultiplayerRunHudSnapshot snap = _viewModel.Snapshot;
            if (phaseText != null)
            {
                phaseText.text = _textResolver.Resolve(_viewModel.EffectivePhaseKey);
            }

            if (progressText != null)
            {
                progressText.text = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}/{1} · r{2}",
                    _viewModel.DisplayedEncounter,
                    snap.EncounterCount,
                    snap.Revision);
            }

            if (statusText != null)
            {
                statusText.text = _textResolver.Resolve(_viewModel.EffectiveStatusKey);
            }

            if (choiceHintText != null)
            {
                choiceHintText.gameObject.SetActive(snap.IsChoosing);
                if (snap.IsChoosing)
                {
                    choiceHintText.text = _textResolver.Resolve(_viewModel.ChoiceHintKey);
                }
            }

            IReadOnlyList<MultiplayerChoiceOption> choices = snap.Choices;
            for (int i = 0; i < choiceButtons.Length; i++)
            {
                Button button = choiceButtons[i];
                if (button == null)
                {
                    continue;
                }

                bool show = snap.IsChoosing && i < choices.Count;
                button.gameObject.SetActive(show);
                if (!show)
                {
                    continue;
                }

                MultiplayerChoiceOption option = choices[i];
                button.interactable = option.Selectable && !snap.LocalChoiceCommitted;
                TMP_Text label = button.GetComponentInChildren<TMP_Text>(true);
                if (label != null)
                {
                    label.text = _textResolver.Resolve(option.LabelKey);
                }
            }

            RefreshRescueBanner();
        }

        private void RefreshRescueBanner()
        {
            if (_viewModel == null || rescueRoot == null)
            {
                return;
            }

            bool visible = _viewModel.IsRescueVisible;
            rescueRoot.SetActive(visible);
            if (!visible)
            {
                return;
            }

            MultiplayerRescueSnapshot rescue = _viewModel.Rescue;
            if (rescueTitleText != null)
            {
                string[] args = string.IsNullOrEmpty(rescue.PartnerLabel)
                    ? Array.Empty<string>()
                    : new[] { rescue.PartnerLabel };
                rescueTitleText.text = _textResolver.Resolve(_viewModel.RescueTitleKey, args);
            }

            if (rescueFillImage != null)
            {
                rescueFillImage.fillAmount = rescue.ProgressNormalized;
            }

            if (rescuePercentText != null)
            {
                rescuePercentText.text = Mathf.RoundToInt(rescue.ProgressNormalized * 100f)
                    .ToString(CultureInfo.InvariantCulture) + "%";
            }
        }
    }
}
#endif
