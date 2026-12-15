using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using ZeroEngine.InputSystem;
using ZeroEngine.UI;

namespace ZeroEngine.PlayerSettings.UI
{
    /// <summary>
    /// Binds one settings row to an existing player's input. The caller owns the service, save backend,
    /// localized strings, and any modal used to approve a pending swap.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class SettingsRebindRowController : MonoBehaviour
    {
        private InputBindingService service;
        private SettingsRebindUiRow row;
        private Guid actionId, bindingId;
        private InputRebindOptions options;
        private UIFocusScope scope;
        private EventSystem events;
        private bool capturing, listening, previousNavigation;
        private Guid proposal;
        private IDisposable hold;
        private int suspendedRevision;

        public bool Capturing => capturing;
        public bool AwaitingConfirmation => proposal != Guid.Empty && service?.PendingSwapId == proposal;
        public event Action<InputRebindResult> Result;

        /// <summary>Attach to an authored button. The host draws the text or glyphs from the live binding.</summary>
        public static SettingsRebindRowController BindButton(Button button, InputBindingService service,
            Guid actionId, Guid bindingId, InputRebindOptions options = null)
        {
            if (!button) throw new ArgumentNullException(nameof(button));
            var row = new SettingsRebindUiRow((RectTransform)button.transform, button, null, null);
            return Bind(row, service, actionId, bindingId, options);
        }

        public static SettingsRebindRowController Bind(SettingsRebindUiRow row, InputBindingService service,
            Guid actionId, Guid bindingId, InputRebindOptions options = null)
        {
            if (row == null) throw new ArgumentNullException(nameof(row));
            if (service == null) throw new ArgumentNullException(nameof(service));
            if (!row.Root.TryGetComponent<SettingsRebindRowController>(out var controller))
                controller = row.Root.gameObject.AddComponent<SettingsRebindRowController>();
            controller.Unbind();
            controller.row = row;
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
            row = null;
            options = null;
            service = null;
            proposal = Guid.Empty;
        }

        private void Connect()
        {
            if (listening || service == null || row == null) return;
            listening = true;
            row.BindingButton.onClick.AddListener(Begin);
            if (row.ResetButton) row.ResetButton.onClick.AddListener(ResetBinding);
            service.Changed += Refresh;
            Refresh();
        }

        private void Disconnect()
        {
            if (!listening) return;
            listening = false;
            service.Changed -= Refresh;
            if (row.BindingButton) row.BindingButton.onClick.RemoveListener(Begin);
            if (row.ResetButton) row.ResetButton.onClick.RemoveListener(ResetBinding);
            Cancel();
        }

        public void Refresh()
        {
            if (row?.BindingText) row.BindingText.text = service.GetBindingDisplayString(actionId, bindingId);
        }

        public void Begin()
        {
            if (!listening || capturing || service.IsCapturing || service.HasPendingSwap ||
                !row.BindingButton || !row.BindingButton.IsInteractable()) return;
            scope = GetComponentInParent<UIFocusScope>();
            if (scope && !scope.Active) return;
            events = scope ? scope.Events : EventSystem.current;
            if (events && !events.alreadySelecting) events.SetSelectedGameObject(row.BindingButton.gameObject);
            if (!listening) return;
            capturing = true;
            if (events)
            {
                previousNavigation = events.sendNavigationEvents;
                events.sendNavigationEvents = false;
            }
            if (scope)
            {
                hold = scope.HoldNavigation();
                suspendedRevision = scope.Revision;
            }
            if (!listening) { Release(); return; }
            try { service.BeginCapture(actionId, bindingId, options, Completed); }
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
            capturing = false;
            if (events) events.sendNavigationEvents = previousNavigation;
            var panel = scope;
            bool restore = panel && panel.Revision == suspendedRevision && listening &&
                (!events || !events.currentSelectedGameObject ||
                 row.BindingButton && events.currentSelectedGameObject == row.BindingButton.gameObject);
            hold?.Dispose();
            hold = null;
            scope = null;
            events = null;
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
