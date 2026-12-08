using System;
using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.UI
{
    /// <summary>Connects a description's optional details to its page preference, button and host input.</summary>
    [DisallowMultipleComponent]
    public sealed class DescriptionDisclosureView : MonoBehaviour
    {
        [SerializeField] private Button _toggleButton;
        [SerializeField] private GameObject _detailsRoot;
        [SerializeField] private bool _hasDetails = true;

        private readonly DescriptionDisclosure _local = new DescriptionDisclosure();
        private DescriptionDisclosure _page;
        private DescriptionDisclosure Preference => _page ?? _local;

        public bool HasDetails => _hasDetails;
        public bool DetailsVisible => _hasDetails && Preference.Expanded;

        /// <summary>Repaint a custom description or a localized prompt after binding or changing mode.</summary>
        public event Action<bool> RenderRequested;

        /// <summary>Both controls are optional. Use child or sibling objects that can be hidden independently.</summary>
        public void SetControls(Button button, GameObject detailsRoot = null)
        {
            if (_toggleButton) _toggleButton.onClick.RemoveListener(Toggle);
            _toggleButton = button;
            _detailsRoot = detailsRoot;
            if (!isActiveAndEnabled) return;
            if (_toggleButton) _toggleButton.onClick.AddListener(Toggle);
            Render();
        }

        /// <summary>Bind the current item. Pass the same page instance when moving between items.</summary>
        public void Bind(DescriptionDisclosure page, bool hasDetails)
        {
            if (isActiveAndEnabled) Preference.Changed -= OnPreferenceChanged;
            _page = page;
            _hasDetails = hasDetails;
            if (!isActiveAndEnabled) return;
            Preference.Changed += OnPreferenceChanged;
            Render();
        }

        /// <summary>Forward the focused host's details action here. Returns true only when it was consumed.</summary>
        public bool TryToggle()
        {
            if (!isActiveAndEnabled || !_hasDetails) return false;
            Preference.SetExpanded(!Preference.Expanded);
            return true;
        }

        // Parameterless entry for inspector-bound input or UI events.
        public void Toggle() => TryToggle();

        private void OnEnable()
        {
            Preference.Changed += OnPreferenceChanged;
            if (_toggleButton) _toggleButton.onClick.AddListener(Toggle);
            Render();
        }

        private void OnDisable()
        {
            Preference.Changed -= OnPreferenceChanged;
            if (_toggleButton) _toggleButton.onClick.RemoveListener(Toggle);
        }

        private void OnPreferenceChanged(bool expanded) => Render();

        private void Render()
        {
            if (_toggleButton) _toggleButton.gameObject.SetActive(_hasDetails);
            if (_detailsRoot) _detailsRoot.SetActive(DetailsVisible);
            RenderRequested?.Invoke(DetailsVisible);
        }
    }
}
