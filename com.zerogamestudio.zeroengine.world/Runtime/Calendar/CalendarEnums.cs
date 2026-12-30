using System;
using UnityEngine;

namespace ZeroEngine.Calendar
{
    public enum Season { Spring, Summer, Autumn, Winter }

    [Serializable]
    public struct GameDate : IEquatable<GameDate>, IComparable<GameDate>
    {
        public int Year;
        public int Month;
        public int Day;

        public GameDate(int year, int month, int day)
        {
            Year = year;
            Month = Mathf.Clamp(month, 1, 12);
            Day = Mathf.Clamp(day, 1, 30);
        }

        public int TotalDays => Year * 360 + (Month - 1) * 30 + Day;
        public Season Season => (Season)((Month - 1) / 3);
        public int DayOfWeek => (TotalDays - 1) % 7;

        public GameDate AddDays(int days)
        {
            int total = TotalDays + days, y = total / 360, rem = total % 360, m = rem / 30 + 1, d = rem % 30;
            if (d == 0) { d = 30; m--; }
            if (m == 0) { m = 12; y--; }
            return new GameDate(y, m, d);
        }

        public bool Equals(GameDate other) => Year == other.Year && Month == other.Month && Day == other.Day;
        public override bool Equals(object obj) => obj is GameDate other && Equals(other);
        public override int GetHashCode() => TotalDays;
        public int CompareTo(GameDate other) => TotalDays.CompareTo(other.TotalDays);
        public static bool operator ==(GameDate a, GameDate b) => a.Equals(b);
        public static bool operator !=(GameDate a, GameDate b) => !a.Equals(b);
        public static bool operator <(GameDate a, GameDate b) => a.TotalDays < b.TotalDays;
        public static bool operator >(GameDate a, GameDate b) => a.TotalDays > b.TotalDays;
        public static bool operator <=(GameDate a, GameDate b) => a.TotalDays <= b.TotalDays;
        public static bool operator >=(GameDate a, GameDate b) => a.TotalDays >= b.TotalDays;
        public override string ToString() => $"{Year}/{Month:D2}/{Day:D2}";
    }

    [Serializable]
    public struct GameTime
    {
        public int Hour;
        public int Minute;

        public GameTime(int hour, int minute)
        {
            Hour = Mathf.Clamp(hour, 0, 23);
            Minute = Mathf.Clamp(minute, 0, 59);
        }

        public int TotalMinutes => Hour * 60 + Minute;
        public override string ToString() => $"{Hour:D2}:{Minute:D2}";
    }
}
