using System;
using System.Globalization;

namespace ZeroEngine.Multiplayer.Presentation
{
    public enum MultiplayerPeerLifeState : byte
    {
        Alive = 0,
        Downed = 1,
        Dead = 2,
        Disconnected = 3
    }

    /// <summary>
    /// UI-agnostic overhead seat and combat status model for multiplayer actors.
    /// Consumed by ZE.Multiplayer.UI (WorldCombatStatusView) or custom world-space UI.
    /// </summary>
    public readonly struct MultiplayerSeatBadgeModel : IEquatable<MultiplayerSeatBadgeModel>
    {
        public MultiplayerSeatBadgeModel(
            int seatIndex,
            string displayName,
            bool isLocal,
            MultiplayerPeerLifeState lifeState,
            float currentHealth,
            float maxHealth,
            float currentShield = 0f)
        {
            SeatIndex = seatIndex;
            DisplayName = displayName ?? string.Empty;
            IsLocal = isLocal;
            LifeState = lifeState;
            CurrentHealth = currentHealth < 0f ? 0f : currentHealth;
            MaxHealth = maxHealth < 1f ? 1f : maxHealth;
            CurrentShield = currentShield < 0f ? 0f : currentShield;
        }

        public int SeatIndex { get; }
        public string DisplayName { get; }
        public bool IsLocal { get; }
        public MultiplayerPeerLifeState LifeState { get; }
        public float CurrentHealth { get; }
        public float MaxHealth { get; }
        public float CurrentShield { get; }

        public bool HasValidSeat => SeatIndex >= 0;
        public string SeatLabel => HasValidSeat ? "P" + (SeatIndex + 1).ToString(CultureInfo.InvariantCulture) : string.Empty;
        public bool IsDowned => LifeState == MultiplayerPeerLifeState.Downed;
        public bool IsDisconnected => LifeState == MultiplayerPeerLifeState.Disconnected;
        public float HealthNormalized => CurrentHealth >= MaxHealth ? 1f : (CurrentHealth / MaxHealth);

        public bool Equals(MultiplayerSeatBadgeModel other) =>
            SeatIndex == other.SeatIndex &&
            string.Equals(DisplayName, other.DisplayName, StringComparison.Ordinal) &&
            IsLocal == other.IsLocal &&
            LifeState == other.LifeState &&
            Math.Abs(CurrentHealth - other.CurrentHealth) < 0.001f &&
            Math.Abs(MaxHealth - other.MaxHealth) < 0.001f &&
            Math.Abs(CurrentShield - other.CurrentShield) < 0.001f;

        public override bool Equals(object obj) => obj is MultiplayerSeatBadgeModel other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = SeatIndex;
                hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(DisplayName);
                hash = (hash * 397) ^ (IsLocal ? 1 : 0);
                hash = (hash * 397) ^ (int)LifeState;
                return hash;
            }
        }
    }
}
