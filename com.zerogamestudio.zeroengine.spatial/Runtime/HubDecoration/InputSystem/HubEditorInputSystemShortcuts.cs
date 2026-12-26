using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace ZeroEngine.HubDecoration.UI
{
    /// <summary>
    /// Built-in zero-glue Unity InputSystem keyboard shortcut poller for <see cref="HubDecorationEditorPanel"/>.
    /// Compiled only when both uGUI and <c>com.unity.inputsystem</c> are present and enabled.
    /// Automatically registers itself into <see cref="HubDecorationEditorServices.DefaultShortcutPoller"/>
    /// at <see cref="RuntimeInitializeLoadType.AfterAssembliesLoaded"/> (strictly after SubsystemRegistration resets)
    /// so games need zero keyboard boilerplate to support full decoration editing controls.
    /// </summary>
    public static class HubEditorInputSystemShortcuts
    {
        private static readonly Dictionary<Type, PropertyInfo> IsFocusedPropertyCache = new Dictionary<Type, PropertyInfo>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterAssembliesLoaded)]
        private static void RegisterDefaultPoller()
        {
            if (HubDecorationEditorServices.DefaultShortcutPoller == null)
                HubDecorationEditorServices.DefaultShortcutPoller = Poll;
        }

        private static bool IsTextInputFocused()
        {
            var es = EventSystem.current;
            if (es == null)
                return false;
            var selected = es.currentSelectedGameObject;
            if (selected == null)
                return false;
            var legacyInput = selected.GetComponent<InputField>();
            if (legacyInput != null && legacyInput.isFocused)
                return true;

            // Support TMP_InputField or custom text fields without hard-referencing TMP from this optional assembly.
            var behaviours = selected.GetComponents<MonoBehaviour>();
            for (int i = 0; i < behaviours.Length; i++)
            {
                var b = behaviours[i];
                if (b == null) continue;
                Type t = b.GetType();
                if (!IsFocusedPropertyCache.TryGetValue(t, out PropertyInfo prop))
                {
                    PropertyInfo candidate = t.GetProperty("isFocused", BindingFlags.Public | BindingFlags.Instance);
                    prop = candidate != null && candidate.PropertyType == typeof(bool) && candidate.CanRead ? candidate : null;
                    IsFocusedPropertyCache[t] = prop;
                }
                if (prop != null && (bool)prop.GetValue(b))
                    return true;
            }
            return false;
        }

        public static HubEditorShortcutAction Poll()
        {
            var kb = Keyboard.current;
            if (kb == null)
                return HubEditorShortcutAction.None;

            if (IsTextInputFocused())
                return HubEditorShortcutAction.None;

            if (kb.escapeKey.wasPressedThisFrame)
                return HubEditorShortcutAction.Cancel;

            bool ctrl = kb.leftCtrlKey.isPressed || kb.rightCtrlKey.isPressed ||
                        kb.leftCommandKey.isPressed || kb.rightCommandKey.isPressed;
            bool shift = kb.leftShiftKey.isPressed || kb.rightShiftKey.isPressed;

            if (ctrl && kb.zKey.wasPressedThisFrame)
                return shift ? HubEditorShortcutAction.Redo : HubEditorShortcutAction.Undo;
            if (ctrl && kb.yKey.wasPressedThisFrame)
                return HubEditorShortcutAction.Redo;

            if (kb.qKey.wasPressedThisFrame)
                return HubEditorShortcutAction.PrevSlot;
            if (kb.eKey.wasPressedThisFrame)
                return HubEditorShortcutAction.NextSlot;

            if (kb.aKey.wasPressedThisFrame || kb.leftArrowKey.wasPressedThisFrame)
                return HubEditorShortcutAction.MoveLeft;
            if (kb.dKey.wasPressedThisFrame || kb.rightArrowKey.wasPressedThisFrame)
                return HubEditorShortcutAction.MoveRight;
            if (kb.wKey.wasPressedThisFrame || kb.upArrowKey.wasPressedThisFrame)
                return HubEditorShortcutAction.MoveForwardOrUp;
            if (kb.sKey.wasPressedThisFrame || kb.downArrowKey.wasPressedThisFrame)
                return HubEditorShortcutAction.MoveBackOrDown;

            if (kb.pageUpKey.wasPressedThisFrame)
                return HubEditorShortcutAction.MoveVertUp;
            if (kb.pageDownKey.wasPressedThisFrame)
                return HubEditorShortcutAction.MoveVertDown;

            if (kb.rKey.wasPressedThisFrame)
                return HubEditorShortcutAction.Rotate;
            if (kb.fKey.wasPressedThisFrame)
                return HubEditorShortcutAction.Flip;
            if (kb.vKey.wasPressedThisFrame)
                return HubEditorShortcutAction.CycleVariant;
            if (kb.deleteKey.wasPressedThisFrame || kb.backspaceKey.wasPressedThisFrame)
                return HubEditorShortcutAction.Remove;

            if (kb.gKey.wasPressedThisFrame)
                return HubEditorShortcutAction.ToggleGrid;
            if (kb.tabKey.wasPressedThisFrame)
                return HubEditorShortcutAction.ToggleOverview;

            return HubEditorShortcutAction.None;
        }
    }
}
