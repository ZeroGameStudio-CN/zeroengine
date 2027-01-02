using UnityEngine;
using UnityEngine.EventSystems;

namespace ZeroEngine.Console.UI
{
    public static class ConsoleKeyboard
    {
        public static bool IsComposing
        {
            get
            {
                try
                {
                    var events = EventSystem.current;
                    var module = events ? events.currentInputModule : null;
                    if (!module && events) module = events.GetComponent<BaseInputModule>();
                    var source = module ? module.input : null;
                    if (source && source.isActiveAndEnabled) return !string.IsNullOrEmpty(source.compositionString);
                    return !string.IsNullOrEmpty(Input.compositionString);
                }
                catch (System.InvalidOperationException) { return false; }
            }
        }

        public static bool Pressed(KeyCode key) => ConsoleInputBackend.Pressed(key);
        public static bool Held(KeyCode key) => ConsoleInputBackend.Held(key);
        public static bool ShiftHeld => Held(KeyCode.LeftShift) || Held(KeyCode.RightShift);
        public static bool AltHeld => Held(KeyCode.LeftAlt) || Held(KeyCode.RightAlt);
        public static bool CtrlOrCommandHeld => Held(KeyCode.LeftControl) || Held(KeyCode.RightControl) ||
            Held(KeyCode.LeftCommand) || Held(KeyCode.RightCommand);
        public static int ActiveTouchCount => ConsoleInputBackend.ReadActiveTouchCount();
    }
}
