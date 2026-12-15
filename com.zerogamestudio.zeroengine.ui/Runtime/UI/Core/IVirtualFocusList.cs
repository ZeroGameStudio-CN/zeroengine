using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ZeroEngine.UI
{
    /// <summary>
    /// Implement on the scrolling content or its parent. Keys must survive a sort/rebind.
    /// RequestItem returns true when the row exists or is being materialized.
    /// Only GetItem may expose a fully bound Selectable.
    /// </summary>
    public interface IVirtualFocusList
    {
        int Count { get; }
        int Columns { get; }
        bool IsFocusable(int index);
        string KeyAt(int index);
        int IndexOfKey(string key);
        int IndexOf(Selectable item);
        bool RequestItem(int index);
        Selectable GetItem(int index);
    }

    public static class VirtualFocusGrid
    {
        public static int Neighbor(int index, int count, int columns, MoveDirection direction)
        {
            if (columns < 1 || index < 0 || index >= count) return -1;
            return direction switch
            {
                MoveDirection.Left when index % columns > 0 => index - 1,
                MoveDirection.Right when index % columns < columns - 1 && index < count - 1 => index + 1,
                MoveDirection.Up when index >= columns => index - columns,
                MoveDirection.Down when index / columns < (count - 1) / columns =>
                    index >= count - columns ? count - 1 : index + columns,
                _ => -1
            };
        }

        public static int Next(IVirtualFocusList list, int index, MoveDirection direction)
        {
            while ((index = Neighbor(index, list.Count, list.Columns, direction)) >= 0)
                if (list.IsFocusable(index)) return index;
            return -1;
        }

        public static int Restore(IVirtualFocusList list, string key, int previousIndex)
        {
            int size = list.Count;
            if (size <= 0) return -1;
            int index = string.IsNullOrEmpty(key) ? -1 : list.IndexOfKey(key);
            if (index < 0 || index >= size)
                index = UnityEngine.Mathf.Clamp(previousIndex, 0, size - 1);
            if (list.IsFocusable(index)) return index;
            for (int distance = 1; distance < size; ++distance)
            {
                if (distance < size - index && list.IsFocusable(index + distance)) return index + distance;
                if (distance <= index && list.IsFocusable(index - distance)) return index - distance;
            }
            return -1;
        }
    }
}
