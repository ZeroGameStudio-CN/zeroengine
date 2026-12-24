using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

[assembly: InternalsVisibleTo("ZeroEngine.Favorites.Editor.Tests")]

namespace ZeroEngine.Favorites.Editor
{
    public enum FavoriteColorTag
    {
        Slate = 0,
        Blue = 1,
        Sage = 2,
        Amber = 3,
        Rose = 4,
        Violet = 5
    }

    public enum FavoriteDensity
    {
        Compact = 0,
        Cozy = 1
    }

    public enum FavoriteSortMode
    {
        Manual = 0,
        Name = 1,
        Type = 2,
        DateAdded = 3
    }

    public enum FavoriteAssetKind
    {
        Other = 0,
        Prefab = 1,
        ScriptableObject = 2,
        Scene = 3,
        Material = 4,
        Folder = 5,
        Script = 6,
        Audio = 7,
        Texture = 8
    }

    public enum FavoriteItemStatus
    {
        Available = 0,
        Missing = 1,
        SubAssetMissing = 2
    }

    [Serializable]
    public sealed class FavoriteGroup
    {
        public string id = string.Empty;
        public string name = string.Empty;
        public FavoriteColorTag color = FavoriteColorTag.Slate;
        public bool collapsed;
        public int order;
        public long createdUtcTicks;
    }

    [Serializable]
    public sealed class FavoriteEntry
    {
        public string id = string.Empty;
        public string guid = string.Empty;
        public long localFileId;
        public string lastKnownPath = string.Empty;
        public string lastKnownName = string.Empty;
        public string assetTypeName = string.Empty;
        public FavoriteAssetKind kind = FavoriteAssetKind.Other;
        public string alias = string.Empty;
        public string note = string.Empty;
        public FavoriteColorTag color = FavoriteColorTag.Slate;
        public List<string> groupIds = new();
        public int order;
        public long addedUtcTicks;
    }

    [Serializable]
    public sealed class FavoritesDocument
    {
        public int schemaVersion = 1;
        public List<FavoriteGroup> groups = new();
        public List<FavoriteEntry> entries = new();
    }

    [Serializable]
    public sealed class FavoriteGroupTransferDocument
    {
        public int schemaVersion = 1;
        public FavoriteGroup group = new();
        public List<FavoriteEntry> entries = new();
    }

    public readonly struct FavoritesStoreHealth
    {
        public FavoritesStoreHealth(bool canWrite, bool loadedFromBackup, string warningMessage, bool canReset = false)
        {
            CanWrite = canWrite;
            LoadedFromBackup = loadedFromBackup;
            CanReset = canReset;
            WarningMessage = warningMessage ?? string.Empty;
        }

        public bool CanWrite { get; }
        public bool LoadedFromBackup { get; }
        public bool CanReset { get; }
        public string WarningMessage { get; }
        public bool HasWarning => !string.IsNullOrEmpty(WarningMessage);
    }

    public readonly struct FavoritesBatchAddResult
    {
        public FavoritesBatchAddResult(int addedCount, int updatedCount, int existingCount, int rejectedCount, bool saved)
        {
            AddedCount = addedCount;
            UpdatedCount = updatedCount;
            ExistingCount = existingCount;
            RejectedCount = rejectedCount;
            Saved = saved;
        }

        public int AddedCount { get; }
        public int UpdatedCount { get; }
        public int ExistingCount { get; }
        public int RejectedCount { get; }
        public bool Saved { get; }
        public int EffectiveCount => AddedCount + UpdatedCount;
    }

    public readonly struct ResolvedFavoriteAsset
    {
        public ResolvedFavoriteAsset(
            FavoriteEntry entry,
            FavoriteItemStatus status,
            string currentPath,
            UnityEngine.Object asset,
            string originalName,
            string typeLabel,
            FavoriteAssetKind kind)
        {
            Entry = entry;
            Status = status;
            CurrentPath = currentPath ?? string.Empty;
            Asset = asset;
            OriginalName = originalName ?? string.Empty;
            TypeLabel = typeLabel ?? string.Empty;
            Kind = kind;
        }

        public FavoriteEntry Entry { get; }
        public FavoriteItemStatus Status { get; }
        public string CurrentPath { get; }
        public UnityEngine.Object Asset { get; }
        public string OriginalName { get; }
        public string TypeLabel { get; }
        public FavoriteAssetKind Kind { get; }

        public bool IsAvailable => Status == FavoriteItemStatus.Available && Asset != null;
        public string DisplayName => !string.IsNullOrEmpty(Entry?.alias) ? Entry.alias : OriginalName;
        public bool HasAlias => !string.IsNullOrEmpty(Entry?.alias) &&
                                !string.Equals(Entry.alias, OriginalName, StringComparison.Ordinal);
    }

    [Serializable]
    public sealed class PrefabHistoryEntry
    {
        public string guid = string.Empty;
        public string lastKnownPath = string.Empty;
        public string lastKnownName = string.Empty;
        public long lastOpenedUtcTicks;
    }

    [Serializable]
    public sealed class PrefabHistoryDocument
    {
        public int schemaVersion = 1;
        public List<PrefabHistoryEntry> entries = new();
    }
}
