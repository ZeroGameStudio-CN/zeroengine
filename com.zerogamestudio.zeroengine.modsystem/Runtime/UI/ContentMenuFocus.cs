using System;
using UnityEngine;
using UnityEngine.EventSystems;

namespace ZeroEngine.ModSystem.UI
{
    [AddComponentMenu("")]
    public sealed class ContentMenuFocus : MonoBehaviour, ISelectHandler
    {
        internal Action Selected;
        public void OnSelect(BaseEventData eventData) => Selected?.Invoke();
    }
}
