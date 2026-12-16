using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using NativeInput = UnityEngine.InputSystem.InputSystem;

namespace ZeroEngine.InputSystem.Tests
{
    public sealed class BindingTransactionTests
    {
        private InputActionAsset asset;
        private InputActionMap map;
        private InputBindingService service;
        private InputAction jump, dash;
        private Guid Jump => jump.bindings[0].id;
        private Guid Dash => dash.bindings[0].id;
        private int changes;
        private const string Space = "<Keyboard>/space";
        private const string E = "<Keyboard>/e";

        [SetUp]
        public void SetUp()
        {
            changes = 0;
            asset = ScriptableObject.CreateInstance<InputActionAsset>();
            map = asset.AddActionMap("Player");
            jump = map.AddAction("Jump", InputActionType.Button);
            dash = map.AddAction("Dash", InputActionType.Button);
            jump.AddBinding(Space, groups: "Keys");
            dash.AddBinding(E, groups: "Keys");
            service = new InputBindingService(asset);
            service.Changed += Count;
        }

        private void Count() => ++changes;

        [TearDown]
        public void TearDown()
        {
            service.Dispose();
            asset.Disable();
            UnityEngine.Object.DestroyImmediate(asset);
        }

        [Test]
        public void StrictImportRetainsLiveBindingsOnOrphanDuplicateOrBrokenJson()
        {
            jump.ApplyBindingOverride(0, "<Keyboard>/x");
            dash.ApplyBindingOverride(0, "<Keyboard>/y");
            var saved = service.SaveOverrides();
            var removed = Guid.NewGuid().ToString();
            Assert.That(service.TryLoadOverridesStrict(saved.Replace(Jump.ToString(), removed), out var missing), Is.False);
            Assert.That(missing, Is.EqualTo(removed));
            Assert.That(service.TryLoadOverridesStrict(saved.Replace(Jump.ToString(), Dash.ToString()), out _), Is.False);
            Assert.That(service.TryLoadOverridesStrict("{bad json", out _), Is.False);
            Assert.That(service.SaveOverrides(), Is.EqualTo(saved));
            Assert.That(changes, Is.Zero);
            service.ResetAll();
            Assert.That(service.TryLoadOverridesStrict(saved, out _), Is.True);
            Assert.That(service.SaveOverrides(), Is.EqualTo(saved));
            Assert.That(changes, Is.EqualTo(2));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void DirectionAndButtonCanOptIntoAnExchangeInEitherDirection(bool partFirst)
        {
            var move = map.AddAction("Move");
            move.AddCompositeBinding("2DVector(mode=1)").With("Up", "<Keyboard>/w", groups: "Keys");
            var partId = move.bindings[1].id;
            var options = new InputRebindOptions { RequireSwapConfirmation = true };
            InputRebindResult Request() => partFirst
                ? service.TryRebind(move.id, partId, Space, options)
                : service.TryRebind(jump.id, Jump, "<Keyboard>/w", options);
            Assert.That(Request().Status, Is.EqualTo(InputRebindStatus.ConflictRejected));
            options.AllowDirectionalButtonSwap = true;
            Assert.That(Request().Status, Is.EqualTo(InputRebindStatus.ConfirmationRequired));
            options.CanEdit = (a, _) => a != (partFirst ? jump : move);
            Assert.That(service.ConfirmSwap().Success, Is.False);
            Assert.That(changes, Is.Zero);
            options.CanEdit = null;
            Assert.That(Request().Status, Is.EqualTo(InputRebindStatus.ConfirmationRequired));
            Assert.That(service.ConfirmSwap().Success, Is.True);
            Assert.That(move.bindings[1].effectivePath, Is.EqualTo(Space));
            Assert.That(jump.bindings[0].effectivePath, Is.EqualTo("<Keyboard>/w"));
            Assert.That(changes, Is.EqualTo(1));
        }

        [Test]
        public void ContextualChordsArePreservedOnBothLegsOnlyWhenFiltered()
        {
            var chord = map.AddAction("Alternate", InputActionType.Button);
            chord.AddCompositeBinding("OneModifier").With("Modifier", Space, groups:"Keys").With("Binding", E, groups:"Keys");
            var policy = new InputRebindOptions { AllowDirectionalButtonSwap = true };
            Assert.That(service.TryRebind(jump.id, Jump, E, policy).Success, Is.False);
            policy.IsConflictCandidate = (a, b) => a != chord;
            Assert.That(service.TryRebind(jump.id, Jump, E, policy).Success, Is.True);
            Assert.That(chord.bindings[1].effectivePath, Is.EqualTo(Space));
            Assert.That(chord.bindings[2].effectivePath, Is.EqualTo(E));
            Assert.That(dash.bindings[0].effectivePath, Is.EqualTo(Space));
            Assert.That(jump.bindings[0].effectivePath, Is.EqualTo(E));
            Assert.That(changes, Is.EqualTo(1));
        }

        [Test]
        public void DirectionWaitsForRepressAfterTwoUnrelatedControls()
        {
            var pad = NativeInput.AddDevice<Gamepad>();
            try
            {
                var move = map.AddAction("Move");
                move.AddCompositeBinding("2DVector").With("Right","<Gamepad>/dpad/right",groups:"Pad");
                var results = new List<InputRebindResult>();
                var options = new InputRebindOptions { AcceptDevice = d => d == pad, DirectionButtonsOnly = true,
                    RequireSingleButton = true };
                service.BeginCapture(move.id, move.bindings[1].id, options, results.Add);
                NativeInput.QueueStateEvent(pad, new GamepadState { leftStick=Vector2.right }.WithButton(GamepadButton.South));
                NativeInput.Update();
                Assert.That(results, Is.Empty);
                NativeInput.QueueStateEvent(pad, new GamepadState());
                NativeInput.Update();
                NativeInput.QueueStateEvent(pad, new GamepadState { leftStick=Vector2.right });
                NativeInput.Update();
                Assert.That(results.Count, Is.EqualTo(1));
                Assert.That(results[0].Success, Is.True);
                Assert.That(move.bindings[1].effectivePath, Is.EqualTo("<Gamepad>/leftStick/right").IgnoreCase);
            }
            finally { service.CancelCapture(); NativeInput.RemoveDevice(pad); }
        }

        [Test]
        public void SimultaneousButtonsRequireASeparateDeliberatePressWhenRequested()
        {
            var keys = NativeInput.AddDevice<Keyboard>();
            try
            {
                var options = new InputRebindOptions { AcceptDevice = d => d == keys, RequireSingleButton = true };
                var results = new List<InputRebindResult>();
                service.BeginCapture(jump.id, Jump, options, results.Add);
                NativeInput.QueueStateEvent(keys, new KeyboardState(Key.Y, Key.G));
                NativeInput.Update();
                Assert.That(results, Is.Empty);
                NativeInput.QueueStateEvent(keys, new KeyboardState());
                NativeInput.Update();
                NativeInput.QueueStateEvent(keys, new KeyboardState(Key.G));
                NativeInput.Update();
                Assert.That(results.Count, Is.EqualTo(1));
                Assert.That(results[0].Success, Is.True);
                Assert.That(jump.bindings[0].effectivePath, Is.EqualTo("<Keyboard>/g").IgnoreCase);
            }
            finally { service.CancelCapture(); NativeInput.RemoveDevice(keys); }
        }

        [Test]
        public void MultipleConflictsRejectBeforeEditingAnything()
        {
            map.AddAction("Use").AddBinding(E, groups: "Keys");
            var result = service.TryApplyOverride(jump.id, Jump, E);
            Assert.That(result.Status, Is.EqualTo(InputRebindStatus.ConflictRejected));
            Assert.That(service.SaveOverrides(), Is.Empty);
            Assert.That(changes, Is.Zero);
        }

        [Test]
        public void NonEditablePeerAndReverseConflictBlockExchange()
        {
            var policy = new InputRebindOptions { CanEdit = (a, _) => a != dash };
            Assert.That(service.TryRebind(jump.id, Jump, E, policy).Status, Is.EqualTo(InputRebindStatus.ConflictRejected));
            map.AddAction("Other").AddBinding(Space, groups: "Keys");
            Assert.That(service.TryApplyOverride(jump.id, Jump, E).Success, Is.False);
            Assert.That(service.SaveOverrides(), Is.Empty);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void FailedStoreRestoresBothBindingsAndTheirPreviousOverrides(bool throws)
        {
            jump.ApplyBindingOverride(0, new InputBinding { overridePath = "<Keyboard>/x", overrideProcessors = "invert" });
            var original = service.SaveOverrides();
            int count = 0;
            var options = new InputRebindOptions
            {
                TrySave = actions =>
                {
                    count = actions.Count;
                    if (throws) throw new InvalidOperationException("offline");
                    return false;
                }
            };
            Assert.That(service.TryRebind(jump.id, Jump, E, options).Status,
                Is.EqualTo(InputRebindStatus.PersistenceFailed));
            Assert.That(count, Is.EqualTo(2));
            Assert.That(service.SaveOverrides(), Is.EqualTo(original));
            Assert.That(changes, Is.Zero);
        }

        [Test]
        public void PreviewCancelConfirmAndStaleApproval()
        {
            var options = new InputRebindOptions { RequireSwapConfirmation = true };
            Assert.That(service.TryRebind(jump.id, Jump, E, options).Status, Is.EqualTo(InputRebindStatus.ConfirmationRequired));
            Assert.That(service.SaveOverrides(), Is.Empty);
            service.CancelSwap();
            Assert.That(service.ConfirmSwap().Success, Is.False);
            service.TryRebind(jump.id, Jump, E, options);
            dash.ApplyBindingOverride(0, "<Keyboard>/h");
            Assert.That(service.ConfirmSwap().Status, Is.EqualTo(InputRebindStatus.StaleProposal));
            dash.RemoveBindingOverride(0);
            service.TryRebind(jump.id, Jump, E, options);
            Assert.That(service.ConfirmSwap().Success, Is.True);
            Assert.That(jump.bindings[0].effectivePath, Is.EqualTo(E));
            Assert.That(dash.bindings[0].effectivePath, Is.EqualTo(Space));
            Assert.That(changes, Is.EqualTo(1));
        }

        [Test]
        public void ScopedResetAndInvalidBatchNeverPartiallyApply()
        {
            jump.AddBinding("<Gamepad>/buttonSouth", groups: "Pad");
            var ui = asset.AddActionMap("UI");
            var help = ui.AddAction("Details");
            help.AddBinding("<Keyboard>/h", groups: "Keys");
            var cancel = ui.AddAction("Cancel");
            cancel.AddBinding("<Keyboard>/escape", groups: "Keys");
            jump.ApplyBindingOverride(0, "<Keyboard>/f");
            jump.ApplyBindingOverride(1, "<Gamepad>/buttonNorth");
            help.ApplyBindingOverride(0, "<Keyboard>/j");
            cancel.ApplyBindingOverride(0, "<Keyboard>/backspace");
            string start = service.SaveOverrides();
            Assert.That(service.ResetBindings(jump.id, new[] { Jump, Guid.NewGuid() }), Is.False);
            Assert.That(service.TryResetGroup(map, "Keys", _ => false, help), Is.False);
            Assert.That(service.SaveOverrides(), Is.EqualTo(start));
            Assert.That(service.TryResetGroup(map, "Keys", _ => true, help), Is.True);
            Assert.That(jump.bindings[0].effectivePath, Is.EqualTo(Space));
            Assert.That(jump.bindings[1].effectivePath, Is.EqualTo("<Gamepad>/buttonNorth"));
            Assert.That(help.bindings[0].effectivePath, Is.EqualTo("<Keyboard>/h"));
            Assert.That(cancel.bindings[0].effectivePath, Is.EqualTo("<Keyboard>/backspace"));
            Assert.That(changes, Is.EqualTo(1));
        }

        [Test]
        public void DisplayUsesRuntimeGuidGroupAndLogicalPart()
        {
            var move = map.AddAction("Move");
            move.AddCompositeBinding("2DVector").With("Up","<Keyboard>/w",groups:"Keys")
                .With("Down","<Keyboard>/s",groups:"Keys");
            var parts = new List<InputBinding>();
            move.ApplyBindingOverride(1, "<Keyboard>/x");
            Assert.That(service.ResolveHint(move.id, "Keys", parts, "up"), Is.True);
            Assert.That(parts.Count, Is.EqualTo(1));
            Assert.That(parts[0].effectivePath, Is.EqualTo("<Keyboard>/x"));
            Assert.That(service.ResolveHint(move.id, "Keys", parts), Is.True);
            Assert.That(parts.Count, Is.EqualTo(2));
            Assert.That(service.ResolveHint(move.id, "Pad", parts), Is.False);
            Assert.That(parts, Is.Empty);
        }

        [Test]
        public void SwitchHidRetainsAutomaticNintendoGlyphsAndExplicitOverrides()
        {
            var pad = NativeInput.AddDevice<UnityEngine.InputSystem.Switch.SwitchProControllerHID>();
            try
            {
                var tracker = new InputDevicePresentationTracker();
                tracker.RecordIntent(pad);
                Assert.That(tracker.Current.GlyphStyle, Is.EqualTo(GamepadGlyphStyle.Nintendo));
                tracker.SetGlyphStyle(GamepadGlyphStyle.Xbox);
                Assert.That(tracker.Current.GlyphStyle, Is.EqualTo(GamepadGlyphStyle.Xbox));
                tracker.SetGlyphStyle(GamepadGlyphStyle.Auto);
                Assert.That(tracker.Current.GlyphStyle, Is.EqualTo(GamepadGlyphStyle.Nintendo));
            }
            finally { NativeInput.RemoveDevice(pad); }
        }

        [Test]
        public void GamepadIntentRejectsDriftAndDiagonalCapture()
        {
            var pad = NativeInput.AddDevice<Gamepad>();
            try
            {
                var tracker = new InputDevicePresentationTracker();
                Assert.That(tracker.TryRecordIntent(pad.leftStick, .01f), Is.False);
                Assert.That(tracker.TryRecordIntent(pad.buttonSouth, 1f), Is.True);
                Assert.That(InputBindingService.IsDominantDirection(pad.leftStick, pad.leftStick.up, new Vector2(.7f,.72f)), Is.False);
                Assert.That(InputBindingService.IsDominantDirection(pad.leftStick, pad.leftStick.up, new Vector2(.1f,.78f)), Is.True);
                Assert.That(InputBindingService.IsDominantDirection(pad.leftStick, pad.leftStick.down, Vector2.up), Is.False);
                tracker.SetGlyphStyle(GamepadGlyphStyle.Nintendo);
                Assert.That(tracker.Current.GlyphStyle, Is.EqualTo(GamepadGlyphStyle.Nintendo));
            }
            finally { NativeInput.RemoveDevice(pad); }
        }

        [Test]
        public void RemovalCancelsOnlyOwningDeviceEvenAfterUnpairing()
        {
            var pad = NativeInput.AddDevice<Gamepad>();
            var guest = NativeInput.AddDevice<Gamepad>();
            try
            {
                jump.Enable();
                var outcomes = new List<InputRebindResult>();
                bool paired = true;
                service.BeginCapture(jump.id, Jump,
                    new InputRebindOptions { AcceptDevice = d => paired && d == pad }, outcomes.Add);
                NativeInput.RemoveDevice(guest);
                Assert.That(service.IsCapturing, Is.True);
                paired = false;
                NativeInput.RemoveDevice(pad);
                Assert.That(service.IsCapturing, Is.False);
                Assert.That(outcomes.Count, Is.EqualTo(1));
                Assert.That(outcomes[0].Status, Is.EqualTo(InputRebindStatus.Cancelled));
                Assert.That(jump.enabled, Is.True);
                Assert.That(changes, Is.Zero);
            }
            finally
            {
                service.CancelCapture();
                if (guest.added) NativeInput.RemoveDevice(guest);
                if (pad.added) NativeInput.RemoveDevice(pad);
            }
        }

        [Test]
        public void ActualStickCaptureWaitsForDominantDirection()
        {
            var pad = NativeInput.AddDevice<Gamepad>();
            try
            {
                var move = map.AddAction("Move");
                move.AddCompositeBinding("2DVector").With("Up", "<Gamepad>/dpad/up", groups: "Pad")
                    .With("Down", "<Gamepad>/dpad/down", groups: "Pad");
                var results = new List<InputRebindResult>();
                var options = new InputRebindOptions { AcceptDevice = d => d == pad, DirectionButtonsOnly = true,
                    ExpectedControlPath = "<Gamepad>" };
                service.BeginCapture(move.id, move.bindings[1].id, options, results.Add);
                NativeInput.QueueStateEvent(pad, new GamepadState { leftStick = new Vector2(.78f, .8f) });
                NativeInput.Update();
                Assert.That(service.IsCapturing, Is.True, "reject diagonals");
                NativeInput.QueueStateEvent(pad, new GamepadState());
                NativeInput.Update();
                NativeInput.QueueStateEvent(pad, new GamepadState { leftStick = Vector2.up });
                NativeInput.Update();
                Assert.That(results.Count, Is.EqualTo(1));
                Assert.That(results[0].Success, Is.True);
                Assert.That(move.bindings[1].effectivePath, Is.EqualTo("<Gamepad>/leftStick/up").IgnoreCase);
                Assert.That(changes, Is.EqualTo(1));
            }
            finally
            {
                service.CancelCapture();
                NativeInput.RemoveDevice(pad);
            }
        }

        [Test]
        public void PathRestrictionsAndProtectedBindingsAlsoApplyOutsideCapture()
        {
            var options = new InputRebindOptions
            {
                ExpectedControlPath = "<Keyboard>",
                ExcludedPaths = new[] { "<Keyboard>/escape" },
                CanEdit = (action, _) => action == jump
            };
            Assert.That(service.TryRebind(jump.id, Jump, "<Keyboard>/escape", options).Status,
                Is.EqualTo(InputRebindStatus.IncompatibleControl));
            Assert.That(service.TryRebind(jump.id, Jump, "<Gamepad>/buttonSouth", options).Success, Is.False);
            Assert.That(service.TryRebind(jump.id, Jump, E, options).Status, Is.EqualTo(InputRebindStatus.ConflictRejected));
            dash.ApplyBindingOverride(0, "<Keyboard>/y");
            jump.ApplyBindingOverride(0, "<Keyboard>/g");
            Assert.That(service.TryResetBindings(dash.id, new[] { Dash }, canEdit: options.CanEdit), Is.False);
            Assert.That(service.TryResetGroup(map, "Keys", canEdit: options.CanEdit), Is.True);
            Assert.That(dash.bindings[0].effectivePath, Is.EqualTo("<Keyboard>/y"));
            Assert.That(jump.bindings[0].effectivePath, Is.EqualTo(Space));
        }

        [Test]
        public void ExplicitSessionIntentHonorsTheRunningAssetsDeviceMask()
        {
            var selected = NativeInput.AddDevice<Gamepad>();
            var guest = NativeInput.AddDevice<Gamepad>();
            try
            {
                asset.devices = new InputDevice[] { selected };
                using var player = new PlayerInputSession(asset);
                Assert.That(player.RecordIntent(guest.buttonSouth, 1), Is.False);
                Assert.That(player.RecordIntent(selected.buttonSouth, 1), Is.True);
                Assert.That(player.Devices.Device, Is.SameAs(selected));
                Assert.That(map.enabled, Is.False);
            }
            finally
            {
                NativeInput.RemoveDevice(selected);
                NativeInput.RemoveDevice(guest);
            }
        }

        [Test]
        public void CaptureHonorsPlayerAndMultipleCancelPaths()
        {
            var keys = NativeInput.AddDevice<Keyboard>();
            var guest = NativeInput.AddDevice<Keyboard>();
            try
            {
                jump.Enable();
                var options = new InputRebindOptions
                {
                    AcceptDevice = d => d == keys,
                    CancelPaths = new[] { "<Keyboard>/backspace", "<Keyboard>/escape" }
                };
                var outcomes = new List<InputRebindResult>();
                service.BeginCapture(jump.id, Jump, options, outcomes.Add);
                NativeInput.QueueStateEvent(guest, new KeyboardState(Key.Q));
                NativeInput.Update();
                Assert.That(service.IsCapturing, Is.True);
                NativeInput.QueueStateEvent(keys, new KeyboardState(Key.Backspace));
                NativeInput.Update();
                Assert.That(outcomes.Count, Is.EqualTo(1));
                Assert.That(outcomes[0].Status, Is.EqualTo(InputRebindStatus.Cancelled));
                Assert.That(jump.enabled, Is.True);
                service.BeginCapture(jump.id, Jump, options, outcomes.Add);
                NativeInput.QueueStateEvent(keys, new KeyboardState(Key.F));
                NativeInput.Update();
                Assert.That(outcomes.Count, Is.EqualTo(2));
                Assert.That(outcomes[1].Success, Is.True);
                Assert.That(jump.bindings[0].effectivePath, Is.EqualTo("<Keyboard>/f").IgnoreCase);
                Assert.That(changes, Is.EqualTo(1));
                Assert.That(jump.enabled, Is.True);
            }
            finally
            {
                service.CancelCapture();
                NativeInput.RemoveDevice(guest);
                NativeInput.RemoveDevice(keys);
            }
        }
    }
}
