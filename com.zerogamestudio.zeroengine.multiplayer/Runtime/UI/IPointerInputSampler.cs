#if ZE_MULTIPLAYER_HAS_UI
using System;
using UnityEngine;
using ZeroEngine.Multiplayer.Presence;

namespace ZeroEngine.Multiplayer.UI
{
    /// <summary>
    /// Platform-neutral local pointer input sample consumed by <see cref="MultiplayerPointerOverlayBinder"/>.
    /// </summary>
    public readonly struct PointerInputSample
    {
        public PointerInputSample(
            bool hasPointer,
            bool shouldHide,
            PointerInputSourceKind sourceKind,
            Vector2 screenPosition,
            bool primaryActionPressed = false,
            bool secondaryActionPressed = false,
            uint semanticTargetId = 0u)
        {
            HasPointer = hasPointer;
            ShouldHide = shouldHide;
            SourceKind = sourceKind;
            ScreenPosition = screenPosition;
            PrimaryActionPressed = primaryActionPressed;
            SecondaryActionPressed = secondaryActionPressed;
            SemanticTargetId = semanticTargetId;
        }

        public bool HasPointer { get; }
        public bool ShouldHide { get; }
        public PointerInputSourceKind SourceKind { get; }
        public Vector2 ScreenPosition { get; }
        public bool PrimaryActionPressed { get; }
        public bool SecondaryActionPressed { get; }
        public uint SemanticTargetId { get; }

        public static PointerInputSample Hidden(PointerInputSourceKind sourceKind)
        {
            return new PointerInputSample(false, true, sourceKind, Vector2.zero);
        }

        public static PointerInputSample Active(
            PointerInputSourceKind sourceKind,
            Vector2 screenPosition,
            bool primaryActionPressed = false,
            bool secondaryActionPressed = false,
            uint semanticTargetId = 0u)
        {
            return new PointerInputSample(
                true,
                false,
                sourceKind,
                screenPosition,
                primaryActionPressed,
                secondaryActionPressed,
                semanticTargetId);
        }
    }

    /// <summary>
    /// Abstraction over mouse, touch, and gamepad/focus pointer input so <c>ZeroEngine.Multiplayer.UI</c>
    /// stays decoupled from <c>Unity.InputSystem</c>.
    /// </summary>
    public interface IPointerInputSampler
    {
        bool IsAvailable { get; }
        bool TrySample(out PointerInputSample sample);
        void NotifyApplicationFocus(bool hasFocus);
        void NotifyApplicationPause(bool paused);
    }

    /// <summary>
    /// Optional factory hook allowing <c>ZeroEngine.Multiplayer.UI.InputSystem</c> to register its default sampler
    /// without introducing an assembly reference from <c>ZeroEngine.Multiplayer.UI</c> to <c>Unity.InputSystem</c>.
    /// </summary>
    public static class PointerInputSamplerRegistry
    {
        private static Func<IPointerInputSampler> _defaultFactory;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            _defaultFactory = null;
        }

        public static void RegisterDefaultFactory(Func<IPointerInputSampler> factory)
        {
            _defaultFactory = factory;
        }

        public static IPointerInputSampler CreateDefault()
        {
            Func<IPointerInputSampler> factory = _defaultFactory;
            if (factory != null)
            {
                IPointerInputSampler created = factory();
                if (created != null && created.IsAvailable)
                {
                    return created;
                }
            }

            return new LegacyPointerInputSampler();
        }
    }
}
#endif
