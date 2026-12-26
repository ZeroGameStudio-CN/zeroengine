using System;

namespace ZeroEngine.Rooms
{
    [Serializable]
    public struct RoomCountRange : IEquatable<RoomCountRange>
    {
        public int Min;
        public int Max;

        public RoomCountRange(int min, int max)
        {
            Min = min;
            Max = max;
            Validate();
        }

        public bool IsExact => Min == Max;
        public bool Contains(int value) => value >= Min && value <= Max;
        public void Validate(string name = "count")
        {
            if (Min < 0 || Max < Min)
                throw new ArgumentException(name + " must satisfy 0 <= Min <= Max (" + Min + "–" + Max + ").");
        }

        public static RoomCountRange Exact(int value) => new RoomCountRange(value, value);
        public static RoomCountRange UpTo(int maximum) => new RoomCountRange(0, maximum);
        public bool Equals(RoomCountRange other) => Min == other.Min && Max == other.Max;
        public override bool Equals(object obj) => obj is RoomCountRange other && Equals(other);
        public override int GetHashCode() => unchecked(Min * 397 ^ Max);
        public override string ToString() => Min + "–" + Max;
        public static bool operator ==(RoomCountRange left, RoomCountRange right) => left.Equals(right);
        public static bool operator !=(RoomCountRange left, RoomCountRange right) => !left.Equals(right);
    }
}
