using System;

namespace ZeroEngine.EditorUI.Toolkit
{
    /// <summary>
    /// Shared editing transaction contract for interactive Design System input controls
    /// (sliders, ranges, 2D pads). Separates live preview from final commit/cancel so
    /// SerializedProperty / Odin / Undo adapters record exactly one Undo step per gesture
    /// and never leak dirty state after Escape cancellation or unexpected detach.
    /// </summary>
    public interface IZeEditableControl<T>
    {
        T Value { get; set; }
        bool IsEditing { get; }

        /// <summary>Raised once when an interactive drag or continuous edit begins (passes starting value).</summary>
        event Action<T> EditStarted;

        /// <summary>Raised on every live preview update and discrete edit.</summary>
        event Action<T> ValueChanged;

        /// <summary>Raised exactly once when a drag finishes or a numeric/keyboard edit commits.</summary>
        event Action<T> ValueCommitted;

        /// <summary>Raised when an active edit is cancelled (e.g. Escape or detach), restoring starting value.</summary>
        event Action<T> EditCancelled;

        /// <summary>Updates control display from external data without raising any edit events.</summary>
        void SetValueWithoutNotify(T value);

        /// <summary>Cancels an active gesture, restoring the value captured at <see cref="EditStarted"/>.</summary>
        bool CancelActiveDrag();
    }
}
