using UnityEngine;
using UnityEngine.EventSystems;

namespace ZeroEngine.UI
{
    /// <summary>A scrollbar receives the original pointer event instead of its ScrollRect.</summary>
    [DisallowMultipleComponent, AddComponentMenu("")]
    public sealed class ScrollFocusHandle : MonoBehaviour, IPointerDownHandler
    {
        internal ScrollFocus Owner { get; set; }

        public void OnPointerDown(PointerEventData data)
        {
            if (Owner && Owner.isActiveAndEnabled) Owner.TakeOver();
        }
    }
}
