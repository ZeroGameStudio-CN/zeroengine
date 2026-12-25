using System;
using System.Collections.Generic;

namespace ZeroEngine.Leaderboards.Delivery
{
    /// <summary>
    /// Zero-allocation-friendly local page window calculator for leaderboard UI panels
    /// so displaying up to 1,000+ entries never rebuilds giant rich-text meshes.
    /// </summary>
    public readonly struct LeaderboardPageWindow
    {
        public int PageIndex { get; }
        public int PageSize { get; }
        public int TotalCount { get; }
        public int PageCount { get; }
        public int StartIndex { get; }
        public int Count { get; }

        public bool HasPrevious => PageIndex > 0;
        public bool HasNext => PageIndex + 1 < PageCount;

        private LeaderboardPageWindow(int pageIndex, int pageSize, int totalCount, int pageCount, int startIndex, int count)
        {
            PageIndex = pageIndex;
            PageSize = pageSize;
            TotalCount = totalCount;
            PageCount = pageCount;
            StartIndex = startIndex;
            Count = count;
        }

        public static LeaderboardPageWindow Compute(int totalCount, int requestedPageIndex, int pageSize = 50)
        {
            if (pageSize < 1) throw new ArgumentOutOfRangeException(nameof(pageSize));
            int safeTotal = Math.Max(0, totalCount);
            int pageCount = safeTotal == 0 ? 1 : (safeTotal + pageSize - 1) / pageSize;
            int clampedPage = Math.Max(0, Math.Min(requestedPageIndex, pageCount - 1));
            int start = clampedPage * pageSize;
            int count = Math.Max(0, Math.Min(pageSize, safeTotal - start));
            return new LeaderboardPageWindow(clampedPage, pageSize, safeTotal, pageCount, start, count);
        }

        public static int FindPageIndex<T>(IReadOnlyList<T> items, Predicate<T> match, int pageSize = 50)
        {
            if (items == null || match == null || pageSize < 1) return -1;
            for (int i = 0; i < items.Count; i++)
            {
                if (match(items[i])) return i / pageSize;
            }
            return -1;
        }
    }
}
