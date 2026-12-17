using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.LowLevel;
using NativeInput = UnityEngine.InputSystem.InputSystem;
using Operation = UnityEngine.InputSystem.InputActionRebindingExtensions.RebindingOperation;

namespace ZeroEngine.InputSystem
{
    public sealed partial class InputBindingService : IDisposable
    {
        private Operation active;
        private bool startingCapture;
        private bool cancelPendingStart;
        private bool disposed;
        public bool IsCapturing => active != null || startingCapture;

        public void CancelCapture()
        {
            if (startingCapture) cancelPendingStart = true;
            active?.Cancel();
        }

        public void Dispose()
        {
            disposed = true;
            Changed = null;
            CancelSwap();
            CancelCapture();
        }

        /// <summary>Capture one slot. Own this service for the lifetime of one player's runtime action asset.</summary>
        public Operation BeginCapture(Guid actionId, Guid bindingId, InputRebindOptions options,
            Action<InputRebindResult> completed)
        {
            if (completed == null) throw new ArgumentNullException(nameof(completed));
            if (disposed) throw new ObjectDisposedException(nameof(InputBindingService));
            Operation Reject(InputRebindStatus reason)
            {
                completed(new InputRebindResult(reason, actionId, bindingId));
                return null;
            }

            if (IsCapturing || HasPendingSwap || committing) return Reject(InputRebindStatus.Busy);
            if (!TryFindAction(actionId, out var action)) return Reject(InputRebindStatus.InvalidAction);
            int index = FindBindingIndex(action, bindingId);
            if (index < 0 || action.bindings[index].isComposite ||
                options?.CanEdit?.Invoke(action, action.bindings[index]) == false)
                return Reject(InputRebindStatus.InvalidBinding);

            options ??= new InputRebindOptions();
            var savedPath = action.bindings[index].effectivePath;
            bool wasEnabled = action.enabled;
            float timeout = Mathf.Max(.1f, options.TimeoutSeconds);
            double deadline = InputState.currentTime + timeout;
            var result = new InputRebindResult(InputRebindStatus.Cancelled, actionId, bindingId);
            var stickValues = new Dictionary<StickControl, Vector2>();
            Operation operation = null;
            bool finished = false, cancelRequested = false;
            // Pairing filters can stop accepting a device before the removal callback reaches us.
            var paired = new HashSet<InputDevice>();
            foreach (var device in NativeInput.devices)
                if (Accept(device)) paired.Add(device);

            bool Accept(InputDevice device) =>
                deviceFilter?.Invoke(device) != false && options.AcceptDevice?.Invoke(device) != false;

            void ReadEvent(InputEventPtr evt, InputDevice device)
            {
                if (finished || cancelRequested || !evt.valid || evt.handled || !Accept(device) ||
                    (!evt.IsA<StateEvent>() && !evt.IsA<DeltaStateEvent>())) return;

                // WithCancelingThrough replaces the previous path. Resolve every permitted exit on this player's devices.
                if (options.CancelPaths != null)
                {
                    foreach (var control in evt.EnumerateChangedControls(device))
                    {
                        if (!(control is ButtonControl button) ||
                            !button.ReadValueFromEvent(evt, out float value) || value < button.pressPointOrDefault) continue;
                        foreach (var path in options.CancelPaths)
                        {
                            if (string.IsNullOrEmpty(path) || !InputControlPath.Matches(path, control)) continue;
                            evt.handled = true;
                            // The Input System may still invoke the operation's own event callback
                            // this update. Disposing its candidate list here would invalidate that callback.
                            cancelRequested = true;
                            return;
                        }
                    }
                }
                if (options.DirectionButtonsOnly && device is Gamepad pad)
                {
                    ReadStick(pad.leftStick, evt);
                    ReadStick(pad.rightStick, evt);
                }
            }

            void ReadStick(StickControl stick, InputEventPtr evt)
            {
                if (stick != null && stick.ReadValueFromEvent(evt, out Vector2 sample))
                    stickValues[stick] = sample;
            }

            void AfterUpdate()
            {
                if (cancelRequested && !finished) operation.Cancel();
            }

            void DeviceChanged(InputDevice device, InputDeviceChange change)
            {
                if (finished) return;
                if (change is InputDeviceChange.Disconnected or InputDeviceChange.Removed)
                {
                    if (paired.Contains(device) || Accept(device)) operation.Cancel();
                }
                else if (change is InputDeviceChange.Added or InputDeviceChange.Reconnected && Accept(device))
                    paired.Add(device);
            }

            void Cleanup()
            {
                finished = true;
                startingCapture = false;
                cancelPendingStart = false;
                NativeInput.onAfterUpdate -= AfterUpdate;
                NativeInput.onEvent -= ReadEvent;
                NativeInput.onDeviceChange -= DeviceChanged;
                active = null;
                operation?.Dispose();
                if (wasEnabled) action.Enable();
            }

            void Finish(InputRebindResult final)
            {
                if (finished) return;
                Cleanup();
                bool notify = refreshAfterCapture;
                refreshAfterCapture = false;
                try { if (notify) Changed?.Invoke(); }
                finally { completed(final); }
            }

            void Candidate(Operation op)
            {
                if (cancelRequested || finished) return;
                for (int i = op.candidates.Count - 1; i >= 0; --i)
                {
                    var control = op.candidates[i];
                    // Keyboard.anyKey and modifier aliases can describe the same physical press.
                    if (options.RequireSingleButton && control.device is Keyboard keys &&
                        (control == keys.anyKey || control.synthetic) ||
                        !Accept(control.device) || !MatchesCapturePath(options, control) || options.DirectionButtonsOnly &&
                        control.parent is StickControl stick && stickValues.TryGetValue(stick, out var sample) &&
                        !IsDominantDirection(stick, control, sample)) op.RemoveCandidate(control);
                }
                if (options.RequireSingleButton && op.candidates.Count > 1)
                {
                    for (int i = op.candidates.Count - 1; i >= 0; --i)
                        op.RemoveCandidate(op.candidates[i]);
                    return;
                }
                if (op.candidates.Count > 0) op.Complete();
            }

            try
            {
                startingCapture = true;
                cancelPendingStart = false;
                action.Disable();
                if (disposed || cancelPendingStart)
                {
                    Finish(new InputRebindResult(InputRebindStatus.Cancelled, actionId, bindingId));
                    return null;
                }
                operation = action.PerformInteractiveRebinding(index);
                active = operation;
                startingCapture = false;
                operation.WithCancelingThrough((string)null)
                    .WithTimeout(timeout)
                    .WithMatchingEventsBeingSuppressed(false)
                    .OnMatchWaitForAnother(0f)
                    .OnComputeScore((control, evt) =>
                    {
                        if (cancelRequested || !Accept(control.device) || !MatchesCapturePath(options, control)) return -1f;
                        evt.handled = true;
                        float magnitude = control is AxisControl axis && axis.ReadValueFromEvent(evt, out var scalar)
                            ? Mathf.Abs(scalar)
                            : control is Vector2Control vector && vector.ReadValueFromEvent(evt, out var pair)
                                ? pair.magnitude : 1f;
                        return magnitude + (control.synthetic ? 0f : 1f);
                    })
                    .OnPotentialMatch(Candidate)
                    .OnApplyBinding((op, path) =>
                    {
                        if (index >= action.bindings.Count || action.bindings[index].id != bindingId ||
                            action.bindings[index].effectivePath != savedPath)
                        {
                            result = new InputRebindResult(InputRebindStatus.InvalidBinding, actionId, bindingId);
                            return;
                        }
                        result = Apply(actionId, bindingId, path, options, op.selectedControl, null);
                    })
                    .OnCancel(_ => Finish(new InputRebindResult(InputState.currentTime >= deadline
                        ? InputRebindStatus.TimedOut : InputRebindStatus.Cancelled, actionId, bindingId)))
                    .OnComplete(_ => Finish(result));

                if (options.DirectionButtonsOnly)
                    operation.WithExpectedControlType<ButtonControl>().WithMagnitudeHavingToBeGreaterThan(.5f);
                if (!string.IsNullOrWhiteSpace(options.ExpectedControlPath))
                    operation.WithControlsHavingToMatchPath(options.ExpectedControlPath);
                if (options.ExcludedPaths != null)
                    foreach (var path in options.ExcludedPaths)
                        if (!string.IsNullOrWhiteSpace(path)) operation.WithControlsExcluding(path);

                NativeInput.onAfterUpdate += AfterUpdate;
                NativeInput.onEvent += ReadEvent;
                NativeInput.onDeviceChange += DeviceChanged;
                operation.Start();
                return operation;
            }
            catch
            {
                if (!finished) Cleanup();
                throw;
            }
        }

        private static bool MatchesCapturePath(InputRebindOptions options, InputControl control) =>
            string.IsNullOrWhiteSpace(options.ExpectedControlPath) ||
            InputControlPath.MatchesPrefix(options.ExpectedControlPath, control);

        public static bool IsDominantDirection(StickControl stick, InputControl direction, Vector2 sample)
        {
            if (stick == null || direction == null) return false;
            float axis, other;
            if (direction == stick.left || direction == stick.right)
            {
                axis = direction == stick.right ? sample.x : -sample.x;
                other = Mathf.Abs(sample.y);
            }
            else if (direction == stick.up || direction == stick.down)
            {
                axis = direction == stick.up ? sample.y : -sample.y;
                other = Mathf.Abs(sample.x);
            }
            else return false;
            return axis >= .5f && (axis - other >= .2f || axis >= other * 1.5f);
        }
    }
}
