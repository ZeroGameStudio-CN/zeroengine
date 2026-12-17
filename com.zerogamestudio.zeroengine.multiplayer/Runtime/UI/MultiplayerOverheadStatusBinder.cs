#if ZE_MULTIPLAYER_HAS_UI
using UnityEngine;
using ZeroEngine.Multiplayer.Presentation;
using ZeroEngine.UI.Combat;

namespace ZeroEngine.Multiplayer.UI
{
    /// <summary>
    /// Bridges <see cref="MultiplayerSeatBadgeModel"/> onto ZE.UI's <see cref="WorldCombatStatusView"/>
    /// so multiplayer games render crisp Sprite/TMP seat badges, HP/shield bars, and downed states
    /// without procedural pixel-matrix textures.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class MultiplayerOverheadStatusBinder : MonoBehaviour
    {
        [SerializeField] private WorldCombatStatusView statusView;
        [SerializeField] private Color localSeatColor = new Color(0.25f, 1f, 0.5f, 1f);
        [SerializeField] private Color remoteSeatColor = new Color(0.3f, 0.65f, 1f, 1f);
        [SerializeField] private Color downedSeatColor = new Color(1f, 0.25f, 0.28f, 1f);
        [SerializeField] private Color disconnectedSeatColor = new Color(0.6f, 0.62f, 0.68f, 0.85f);

        private MultiplayerSeatBadgeModel _lastModel;
        private bool _hasModel;

        public WorldCombatStatusView StatusView => statusView;

        public void ConfigureForRuntime(WorldCombatStatusView view)
        {
            statusView = view;
            _hasModel = false;
        }

        public void Apply(MultiplayerSeatBadgeModel model, bool instant = false)
        {
            if (statusView == null)
            {
                statusView = GetComponent<WorldCombatStatusView>();
                if (statusView == null)
                {
                    return;
                }
            }

            if (_hasModel && _lastModel.Equals(model) && !instant)
            {
                return;
            }

            _lastModel = model;
            _hasModel = true;

            Color badgeColor = ResolveSeatColor(model);
            statusView.SetFaction(model.SeatLabel, badgeColor);
            statusView.SetName(model.DisplayName);
            statusView.SetHealth(model.CurrentHealth, model.MaxHealth, instant);
            statusView.SetShield(model.CurrentShield, model.MaxHealth);
            statusView.SetSelected(model.IsLocal);
            statusView.SetTurnActive(model.IsDowned);
        }

        public Color ResolveSeatColor(MultiplayerSeatBadgeModel model)
        {
            switch (model.LifeState)
            {
                case MultiplayerPeerLifeState.Downed:
                case MultiplayerPeerLifeState.Dead:
                    return downedSeatColor;
                case MultiplayerPeerLifeState.Disconnected:
                    return disconnectedSeatColor;
                default:
                    return model.IsLocal ? localSeatColor : remoteSeatColor;
            }
        }
    }
}
#endif
