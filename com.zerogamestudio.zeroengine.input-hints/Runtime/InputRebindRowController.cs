using System;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using ZeroEngine.Core;
using ZeroEngine.InputSystem;

namespace ZeroEngine.InputHints
{
    /// <summary>
    /// Decoupled rebind row controller with zero dependency on ZeroEngine.Settings or ZeroEngine.UI.
    /// Automatically integrates with any parent IFocusNavigationHost (such as ZeroEngine.UI.UIFocusScope)
    /// to suspend and restore panel navigation cleanly during capture.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class InputRebindRowController : MonoBehaviour
    {
        private InputBindingService service;
        private Button bindingButton;
        private Button resetButton;
        private Text legacyBindingText;
        private TMP_Text tmpBindingText;
        private Guid actionId, bindingId;
        private InputRebindOptions options;
        private IFocusNavigationHost focusHost;
        private EventSystem events;
        private bool capturing, listening;
        private Guid proposal;
        private IDisposable hold;
        private IDisposable navigationLock;
        private int suspendedRevision;

        public bool Capturing => capturing;
        public bool AwaitingConfirmation => proposal != Guid.Empty && service?.PendingSwapId == proposal;
        public event Action<InputRebindResult> Result;
        public event Action Refreshed;

        /// <summary>Attach to an authored button. The host draws glyphs via InputHintPresenter or supplies an optional text label.</summary>
        public static InputRebindRowController BindButton(
            Button button,
            InputBindingService service,
            Guid actionId,
            Guid bindingId,
            InputRebindOptions options = null,
            Button resetButton = null,
            TMP_Text tmpLabel = null,
            Text legacyLabel = null)
        {
            if (!button) throw new ArgumentNullException(nameof(button));
            if (service == null) throw new ArgumentNullException(nameof(service));
            if (!button.TryGetComponent<InputRebindRowController>(out var controller))
                controller = button.gameObject.AddComponent<InputRebindRowController>();
            return Configure(controller, button, service, actionId, bindingId, options, resetButton, tmpLabel, legacyLabel);
        }

        /// <summary>Attach to a row container GameObject when the row root differs from the rebind button.</summary>
        public static InputRebindRowController BindRow(
            GameObject rowRoot,
            Button bindingButton,
            InputBindingService service,
            Guid actionId,
            Guid bindingId,
            InputRebindOptions options = null,
            Button resetButton = null,
            TMP_Text tmpLabel = null,
            Text legacyLabel = null)
        {
            if (!rowRoot) throw new ArgumentNullException(nameof(rowRoot));
            if (!bindingButton) throw new ArgumentNullException(nameof(bindingButton));
            if (service == null) throw new ArgumentNullException(nameof(service));
            if (!rowRoot.TryGetComponent<InputRebindRowController>(out var controller))
                controller = rowRoot.AddComponent<InputRebindRowController>();
            return Configure(controller, bindingButton, service, actionId, bindingId, options, resetButton, tmpLabel, legacyLabel);
        }

        private static InputRebindRowController Configure(
            InputRebindRowController controller,
            Button button,
            InputBindingService service,
            Guid actionId,
            Guid bindingId,
            InputRebindOptions options,
            Button resetButton,
            TMP_Text tmpLabel,
            Text legacyLabel)
        {
            controller.Unbind();
            controller.bindingButton = button;
            controller.resetButton = resetButton;
            controller.tmpBindingText = tmpLabel;
            controller.legacyBindingText = legacyLabel;
            controller.actionId = actionId;
            controller.bindingId = bindingId;
            controller.options = options ?? new InputRebindOptions();
            controller.service = service;
            if (controller.isActiveAndEnabled) controller.Connect();
            return controller;
        }

        private void OnEnable() => Connect();
        private void OnDisable() => Disconnect();

        /// <summary>Release row ownership before returning it to a pool. Bind also releases the previous owner.</summary>
        public void Unbind()
        {
            Disconnect();
            Result = null;
            Refreshed = null;
            bindingButton = null;
            resetButton = null;
            tmpBindingText = null;
            legacyBindingText = null;
            options = null;
            service = null;
            proposal = Guid.Empty;
        }

        private void Connect()
        {
            if (listening || service == null || !bindingButton) return;
            listening = true;
            bindingButton.onClick.AddListener(Begin);
            if (resetButton) resetButton.onClick.AddListener(ResetBinding);
            service.Changed += Refresh;
            Refresh();
        }

        private void Disconnect()
        {
            if (!listening) return;
            listening = false;
            service.Changed -= Refresh;
            if (bindingButton) bindingButton.onClick.RemoveListener(Begin);
            if (resetButton) resetButton.onClick.RemoveListener(ResetBinding);
            Cancel();
        }

        public void Refresh()
        {
            if (service == null) return;
            if (tmpBindingText || legacyBindingText)
            {
                string display = service.GetBindingDisplayString(actionId, bindingId);
                if (tmpBindingText) tmpBindingText.text = display;
                if (legacyBindingText) legacyBindingText.text = display;
            }
            Refreshed?.Invoke();
        }

        public void Begin()
        {
            if (!listening || capturing || service.IsCapturing || service.HasPendingSwap ||
                !bindingButton || !bindingButton.IsInteractable()) return;

            var host = GetComponentInParent<IFocusNavigationHost>();
            if (host != null && !host.Active) return;

            var targetEvents = host?.EventSystemObject as EventSystem;
            if (!targetEvents) targetEvents = EventSystem.current;
            if (targetEvents && !targetEvents.alreadySelecting) targetEvents.SetSelectedGameObject(bindingButton.gameObject);
            if (!listening) return;

            var activeService = service;
            var activeActionId = actionId;
            var activeBindingId = bindingId;
            focusHost = host;
            events = targetEvents;
            capturing = true;
            try
            {
                navigationLock = UINavigationEventLock.Acquire(events);
                if (focusHost != null)
                {
                    hold = focusHost.HoldNavigation();
                    suspendedRevision = focusHost.Revision;
                }
                if (!listening)
                {
                    Release();
                    return;
                }
                activeService.BeginCapture(activeActionId, activeBindingId, options, Completed);
                // Guard against synchronous disable/rebind during action.Disable() before operation started.
                if (capturing && (!listening || !ReferenceEquals(service, activeService) ||
                    actionId != activeActionId || bindingId != activeBindingId))
                {
                    activeService.CancelCapture();
                    if (capturing) Release();
                }
            }
            catch
            {
                if (capturing) Release();
                throw;
            }
        }

        public void Cancel()
        {
            if (capturing) service.CancelCapture();
            if (AwaitingConfirmation)
            {
                service.CancelSwap();
                proposal = Guid.Empty;
                if (listening) Result?.Invoke(new InputRebindResult(InputRebindStatus.Cancelled, actionId, bindingId));
            }
        }

        public void ConfirmSwap()
        {
            if (!AwaitingConfirmation || !listening) return;
            proposal = Guid.Empty;
            var result = service.ConfirmSwap();
            if (listening) Result?.Invoke(result);
        }

        public void ResetBinding()
        {
            if (!listening || service.IsCapturing || service.HasPendingSwap) return;
            var status = service.TryResetBindings(actionId, new[] { bindingId }, options.TrySave, options.CanEdit)
                ? InputRebindStatus.Applied : InputRebindStatus.PersistenceFailed;
            Result?.Invoke(new InputRebindResult(status, actionId, bindingId));
        }

        private void Release()
        {
            if (!capturing && navigationLock == null && hold == null && focusHost == null && !events)
                return;
            capturing = false;
            var navLease = navigationLock;
            navigationLock = null;
            var activeEvents = events;
            events = null;
            var panel = focusHost;
            focusHost = null;
            var focusLease = hold;
            hold = null;

            navLease?.Dispose();
            bool panelAlive = panel != null && (panel is not UnityEngine.Object unityObj || unityObj);
            bool restore = panelAlive && panel.Revision == suspendedRevision && listening &&
                (!activeEvents || !activeEvents.currentSelectedGameObject ||
                 bindingButton && activeEvents.currentSelectedGameObject == bindingButton.gameObject);
            focusLease?.Dispose();
            if (restore && panel.NavigationVisible) panel.Restore();
        }

        private void Completed(InputRebindResult result)
        {
            proposal = result.Status == InputRebindStatus.ConfirmationRequired ? service.PendingSwapId : Guid.Empty;
            Release();
            if (listening) Result?.Invoke(result);
            else if (AwaitingConfirmation) Cancel();
        }
    }
}
