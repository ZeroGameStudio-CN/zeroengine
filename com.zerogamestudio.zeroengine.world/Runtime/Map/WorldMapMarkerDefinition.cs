using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace ZeroEngine.World.Map
{
    public enum WorldMapMarkerCategory { Player, PartyMember, Enemy, Npc, Quest, Waypoint, Building, Portal, Item, Treasure, Shop, Custom }
    public enum WorldMapMarkerVisibility { Always, DiscoveredOnly, Hidden }

    public interface IWorldMapMarkerProvider
    {
        void CollectMarkers(List<WorldMapMarkerDefinition> results);
    }

    public readonly struct WorldMapMarkerDefinition
    {
        public WorldMapMarkerDefinition(string markerId, WorldMapMarkerCategory category, string worldGraphId, string cellId, string anchorId,
            string label, Vector3 worldPosition, Quaternion worldRotation, int priority = 0, WorldMapMarkerVisibility visibility = WorldMapMarkerVisibility.Always)
        {
            MarkerId = markerId ?? string.Empty; Category = category; WorldGraphId = worldGraphId ?? string.Empty;
            CellId = cellId ?? string.Empty; AnchorId = anchorId ?? string.Empty; Label = label ?? string.Empty;
            WorldPosition = worldPosition; WorldRotation = worldRotation; Priority = priority; Visibility = visibility;
        }
        public string MarkerId { get; }
        public WorldMapMarkerCategory Category { get; }
        public string WorldGraphId { get; }
        public string CellId { get; }
        public string AnchorId { get; }
        public string Label { get; }
        public Vector3 WorldPosition { get; }
        public Quaternion WorldRotation { get; }
        public int Priority { get; }
        public WorldMapMarkerVisibility Visibility { get; }
        public bool IsValid => WorldMapStableIdUtility.IsStableId(MarkerId);
    }

    public readonly struct WorldMapMarkerFilter
    {
        private readonly WorldMapMarkerCategory[] _included;

        public WorldMapMarkerFilter(WorldMapMarkerCategory[] includedCategories, bool includeHidden = false, bool includeUndiscovered = false)
        {
            _included = includedCategories == null || includedCategories.Length == 0 ? null : (WorldMapMarkerCategory[])includedCategories.Clone();
            IncludeHidden = includeHidden; IncludeUndiscovered = includeUndiscovered;
        }

        public bool IncludeHidden { get; }
        public bool IncludeUndiscovered { get; }
        public static WorldMapMarkerFilter All => new(null, includeHidden: true, includeUndiscovered: true);

        public bool Allows(WorldMapMarkerDefinition marker, WorldMapDiscoveryState discovery)
        {
            if (_included != null && Array.IndexOf(_included, marker.Category) < 0) return false;
            if (marker.Visibility == WorldMapMarkerVisibility.Hidden && !IncludeHidden) return false;
            if (marker.Visibility == WorldMapMarkerVisibility.DiscoveredOnly && !IncludeUndiscovered)
            {
                if (discovery == null) return false;
                if (!(!string.IsNullOrWhiteSpace(marker.CellId) && discovery.IsCellDiscovered(marker.CellId))
                    && !(!string.IsNullOrWhiteSpace(marker.AnchorId) && discovery.IsAnchorVisited(marker.AnchorId))) return false;
            }
            return true;
        }
    }

    public static class WorldMapStableIdUtility
    {
        public static bool IsStableId(string id)
        {
            if (string.IsNullOrWhiteSpace(id) || id != id.Trim() || !IsAlphaNum(id[0]) || !IsAlphaNum(id[^1])) return false;
            foreach (var c in id) if (!IsAlphaNum(c) && c != '.' && c != '_' && c != '-') return false;
            return true;
        }

        public static string ToStableIdSegment(string value, string fallback = "marker")
        {
            string seg = Sanitize(value);
            if (!string.IsNullOrEmpty(seg)) return seg;
            string fb = Sanitize(fallback);
            return string.IsNullOrEmpty(fb) ? "marker" : fb;
        }

        public static string CreateStableId(string prefix, string value, string fallbackSegment = "marker")
        {
            string p = IsStableId(prefix) ? prefix : ToStableIdSegment(prefix, "map");
            string s = ToStableIdSegment(value, fallbackSegment);
            return string.IsNullOrEmpty(p) ? s : $"{p}.{s}";
        }

        private static string Sanitize(string value)
        {
            var trimmed = value?.Trim();
            if (string.IsNullOrEmpty(trimmed)) return string.Empty;
            var sb = new StringBuilder(trimmed.Length);
            for (int i = 0; i < trimmed.Length; i++)
            {
                char c = char.ToLowerInvariant(trimmed[i]);
                if (IsAlphaNum(c)) sb.Append(c);
                else if (sb.Length > 0 && sb[^1] != '-') sb.Append('-');
            }
            return sb.ToString().Trim('.', '_', '-');
        }

        private static bool IsAlphaNum(char c) => (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9');
    }

    internal static class WorldMapStableId
    {
        public static bool IsStableId(string id) => WorldMapStableIdUtility.IsStableId(id);
    }
}
