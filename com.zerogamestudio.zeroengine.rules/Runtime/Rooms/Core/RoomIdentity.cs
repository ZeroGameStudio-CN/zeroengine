using System;

namespace ZeroEngine.Rooms
{
    internal static class StableIdentity
    {
        internal static string Normalize(string value)
        {
            if (IsCanonicalNonemptyId(value)) return value;
            if (!Guid.TryParseExact(value, "N", out Guid id) || id == Guid.Empty)
                throw new ArgumentException("A nonempty 32-digit stable ID is required.", nameof(value));
            return id.ToString("N");
        }

        private static bool IsCanonicalNonemptyId(string value)
        {
            if (value == null || value.Length != 32) return false;
            bool hasNonzeroDigit = false;
            foreach (char digit in value)
            {
                if ((digit < '0' || digit > '9') && (digit < 'a' || digit > 'f')) return false;
                hasNonzeroDigit |= digit != '0';
            }
            return hasNonzeroDigit;
        }
    }

    [Serializable]
    public readonly struct RoomId : IEquatable<RoomId>, IComparable<RoomId>
    {
        private readonly string value;
        public string Value => value ?? string.Empty;
        public bool IsValid => !string.IsNullOrEmpty(value);
        public RoomId(string value) => this.value = StableIdentity.Normalize(value);
        public bool Equals(RoomId other) => StringComparer.Ordinal.Equals(Value, other.Value);
        public override bool Equals(object other) => other is RoomId id && Equals(id);
        public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);
        public int CompareTo(RoomId other) => StringComparer.Ordinal.Compare(Value, other.Value);
        public override string ToString() => Value;
        public static bool operator ==(RoomId left, RoomId right) => left.Equals(right);
        public static bool operator !=(RoomId left, RoomId right) => !left.Equals(right);
    }

    [Serializable]
    public readonly struct RoomTagId : IEquatable<RoomTagId>, IComparable<RoomTagId>
    {
        private readonly string value;
        public string Value => value ?? string.Empty;
        public bool IsValid => !string.IsNullOrEmpty(value);
        public RoomTagId(string value) => this.value = StableIdentity.Normalize(value);
        public bool Equals(RoomTagId other) => StringComparer.Ordinal.Equals(Value, other.Value);
        public override bool Equals(object other) => other is RoomTagId id && Equals(id);
        public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);
        public int CompareTo(RoomTagId other) => StringComparer.Ordinal.Compare(Value, other.Value);
        public override string ToString() => Value;
        public static bool operator ==(RoomTagId left, RoomTagId right) => left.Equals(right);
        public static bool operator !=(RoomTagId left, RoomTagId right) => !left.Equals(right);
    }

    [Serializable]
    public readonly struct GameModeId : IEquatable<GameModeId>, IComparable<GameModeId>
    {
        private readonly string value;
        public string Value => value ?? string.Empty;
        public bool IsValid => !string.IsNullOrEmpty(value);
        public GameModeId(string value) => this.value = StableIdentity.Normalize(value);
        public bool Equals(GameModeId other) => StringComparer.Ordinal.Equals(Value, other.Value);
        public override bool Equals(object other) => other is GameModeId id && Equals(id);
        public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);
        public int CompareTo(GameModeId other) => StringComparer.Ordinal.Compare(Value, other.Value);
        public override string ToString() => Value;
        public static bool operator ==(GameModeId left, GameModeId right) => left.Equals(right);
        public static bool operator !=(GameModeId left, GameModeId right) => !left.Equals(right);
    }

    [Serializable]
    public readonly struct GenerationProfileId : IEquatable<GenerationProfileId>, IComparable<GenerationProfileId>
    {
        private readonly string value;
        public string Value => value ?? string.Empty;
        public bool IsValid => !string.IsNullOrEmpty(value);
        public GenerationProfileId(string value) => this.value = StableIdentity.Normalize(value);
        public bool Equals(GenerationProfileId other) => StringComparer.Ordinal.Equals(Value, other.Value);
        public override bool Equals(object other) => other is GenerationProfileId id && Equals(id);
        public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);
        public int CompareTo(GenerationProfileId other) => StringComparer.Ordinal.Compare(Value, other.Value);
        public override string ToString() => Value;
        public static bool operator ==(GenerationProfileId left, GenerationProfileId right) => left.Equals(right);
        public static bool operator !=(GenerationProfileId left, GenerationProfileId right) => !left.Equals(right);
    }

    [Serializable]
    public readonly struct StageId : IEquatable<StageId>, IComparable<StageId>
    {
        private readonly string value;
        public string Value => value ?? string.Empty;
        public bool IsValid => !string.IsNullOrEmpty(value);
        public StageId(string value) => this.value = StableIdentity.Normalize(value);
        public bool Equals(StageId other) => StringComparer.Ordinal.Equals(Value, other.Value);
        public override bool Equals(object other) => other is StageId id && Equals(id);
        public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);
        public int CompareTo(StageId other) => StringComparer.Ordinal.Compare(Value, other.Value);
        public override string ToString() => Value;
        public static bool operator ==(StageId left, StageId right) => left.Equals(right);
        public static bool operator !=(StageId left, StageId right) => !left.Equals(right);
    }

    [Serializable]
    public readonly struct PlacementRuleId : IEquatable<PlacementRuleId>, IComparable<PlacementRuleId>
    {
        private readonly string value;
        public string Value => value ?? string.Empty;
        public bool IsValid => !string.IsNullOrEmpty(value);
        public PlacementRuleId(string value) => this.value = StableIdentity.Normalize(value);
        public bool Equals(PlacementRuleId other) => StringComparer.Ordinal.Equals(Value, other.Value);
        public override bool Equals(object other) => other is PlacementRuleId id && Equals(id);
        public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);
        public int CompareTo(PlacementRuleId other) => StringComparer.Ordinal.Compare(Value, other.Value);
        public override string ToString() => Value;
        public static bool operator ==(PlacementRuleId left, PlacementRuleId right) => left.Equals(right);
        public static bool operator !=(PlacementRuleId left, PlacementRuleId right) => !left.Equals(right);
    }

    [Serializable]
    public readonly struct BudgetGroupId : IEquatable<BudgetGroupId>, IComparable<BudgetGroupId>
    {
        private readonly string value;
        public string Value => value ?? string.Empty;
        public bool IsValid => !string.IsNullOrEmpty(value);
        public BudgetGroupId(string value) => this.value = StableIdentity.Normalize(value);
        public bool Equals(BudgetGroupId other) => StringComparer.Ordinal.Equals(Value, other.Value);
        public override bool Equals(object other) => other is BudgetGroupId id && Equals(id);
        public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);
        public int CompareTo(BudgetGroupId other) => StringComparer.Ordinal.Compare(Value, other.Value);
        public override string ToString() => Value;
        public static bool operator ==(BudgetGroupId left, BudgetGroupId right) => left.Equals(right);
        public static bool operator !=(BudgetGroupId left, BudgetGroupId right) => !left.Equals(right);
    }
}

