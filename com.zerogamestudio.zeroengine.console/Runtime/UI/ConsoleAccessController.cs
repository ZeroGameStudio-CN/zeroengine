using System;
using UnityEngine;
using ZeroEngine.Console.Security;
using ZeroEngine.Console.Unity;

namespace ZeroEngine.Console.UI
{
    /// <summary>
    /// Shared Editor/Development console access and Release QA activation controller.
    /// In Release builds, hidden gestures NEVER bypass authentication: when locked they open
    /// the standalone masked ConsoleTicketActivationDialog instead of granting direct access.
    /// </summary>
    [DisallowMultipleComponent, RequireComponent(typeof(ConsoleHost), typeof(NativeConsole))]
    [AddComponentMenu("ZeroEngine/ZE Console Access")]
    public sealed class ConsoleAccessController : MonoBehaviour
    {
        [SerializeField, HideInInspector] private string unlockSequence = string.Empty;
        [SerializeField, Range(0, 12)] private int hiddenCornerTaps = 7;
        [SerializeField, Range(.03f, .15f)] private float hiddenCornerSize = .08f;
        private ConsoleHost host;
        private NativeConsole view;
        private ConsoleTicketActivationDialog activationDialog;
        private IConsoleAccessGate subscribedGate;
        private int sequencePosition, cornerTaps;
        private int[] sequencePrefixes = Array.Empty<int>();
        private float lastInput;
        private bool previousShortcut;
        private bool lastKnownAuthorized;
        private bool threeFingerLatch;

        public bool IsReleaseUnlocked
        {
            get
            {
                var gate = ResolveGate();
                return gate != null && gate.Current.CanOpenConsole && !IsEditorOrDevelopmentEnvironment();
            }
        }

        public bool CanOpen => IsEditorOrDevelopmentEnvironment() || IsReleaseUnlocked;
        public event Action<bool> AccessChanged;

        private void OnEnable()
        {
            host = GetComponent<ConsoleHost>();
            view = GetComponent<NativeConsole>();
            previousShortcut = view.KeyboardShortcutEnabled;
            view.KeyboardShortcutEnabled = false;
            PrepareSequence();
            SubscribeGate();
            lastKnownAuthorized = CanOpen;
        }

        public void ConfigureHiddenPath(string sequence, int cornerTapCount = 7)
        {
            if ((sequence?.Length ?? 0) > 128 || cornerTapCount < 0 || cornerTapCount > 12)
                throw new ArgumentOutOfRangeException(nameof(sequence));
            // In Release builds, plaintext unlock sequences are ignored; only tap-count configures the activation modal trigger.
            unlockSequence = IsEditorOrDevelopmentEnvironment() ? (sequence ?? string.Empty) : string.Empty;
            hiddenCornerTaps = cornerTapCount;
            sequencePosition = cornerTaps = 0;
            PrepareSequence();
        }

        private void PrepareSequence()
        {
            if (unlockSequence.Length > 128) throw new InvalidOperationException("Unlock sequence exceeds its bound.");
            sequencePrefixes = new int[unlockSequence.Length];
            for (int i = 1; i < unlockSequence.Length; i++)
            {
                int prefix = sequencePrefixes[i - 1];
                while (prefix > 0 && unlockSequence[i] != unlockSequence[prefix]) prefix = sequencePrefixes[prefix - 1];
                if (unlockSequence[i] == unlockSequence[prefix]) prefix++;
                sequencePrefixes[i] = prefix;
            }
        }

        public bool FeedHiddenInput(string text)
        {
            if (!IsEditorOrDevelopmentEnvironment()) return false;
            if (string.IsNullOrEmpty(unlockSequence) || string.IsNullOrEmpty(text)) return false;
            foreach (char character in text)
            {
                while (sequencePosition > 0 && character != unlockSequence[sequencePosition]) sequencePosition = sequencePrefixes[sequencePosition - 1];
                if (character == unlockSequence[sequencePosition]) sequencePosition++;
                if (sequencePosition != unlockSequence.Length) continue;
                sequencePosition = 0; Unlock(); return true;
            }
            return false;
        }

        public bool TryUnlock(string sequence)
        {
            if (!IsEditorOrDevelopmentEnvironment()) return false;
            if (string.IsNullOrEmpty(unlockSequence) || !string.Equals(sequence, unlockSequence, StringComparison.Ordinal)) return false;
            Unlock(); return true;
        }

        /// <summary>
        /// Compatibility entry point. In Release builds, NEVER grants unauthenticated access;
        /// opens the signed QA ticket activation dialog instead.
        /// </summary>
        public void Unlock()
        {
            if (!IsEditorOrDevelopmentEnvironment())
            {
                ShowActivationDialog();
                return;
            }
            if (host) host.SetReleaseAccessForSession(true);
            NotifyIfAccessChanged();
        }

        /// <summary>
        /// Safe entry point for project hidden triggers (e.g., 7-tap on version label in Pause/Settings).
        /// Opens the console when already authorized, or opens the masked ticket activation modal in Release.
        /// </summary>
        public void TriggerHiddenAccess()
        {
            if (CanOpen)
            {
                Toggle();
                return;
            }
            ShowActivationDialog();
        }

        public void ShowActivationDialog()
        {
            if (!activationDialog)
                activationDialog = GetComponent<ConsoleTicketActivationDialog>() ?? gameObject.AddComponent<ConsoleTicketActivationDialog>();
            var targetSession = (host ? host.AccessGate as ConsoleAccessSession : null) ?? ConsoleAccess.Current;
            activationDialog.Open(targetSession, () =>
            {
                NotifyIfAccessChanged();
                if (CanOpen && view) view.Open();
            });
        }

        public void Toggle()
        {
            if (!CanOpen) return;
            view.Toggle();
        }

        public void Lock()
        {
            if (view) view.Close();
            if (activationDialog && activationDialog.IsOpen) activationDialog.Close();
            sequencePosition = cornerTaps = 0;
            ResolveGate()?.Lock();
            if (host) host.SetReleaseAccessForSession(false);
            NotifyIfAccessChanged();
        }

        private void Update()
        {
            SubscribeGate();

            if (CanOpen)
            {
                if (!view.IsComposing)
                {
                    bool toggled = ConsoleKeyboard.Pressed(KeyCode.BackQuote) ||
                        (view.AlternateToggleKey != KeyCode.None && ConsoleKeyboard.Pressed(view.AlternateToggleKey));
                    if (!toggled && view.ThreeFingerTapEnabled && Application.isMobilePlatform)
                    {
                        int touches = ConsoleKeyboard.ActiveTouchCount;
                        if (touches == 3 && !threeFingerLatch)
                        {
                            threeFingerLatch = true;
                            toggled = true;
                        }
                        else if (touches < 3)
                        {
                            threeFingerLatch = false;
                        }
                    }
                    if (toggled) Toggle();
                }
                ReadHiddenCorner();
                return;
            }

            if (Time.unscaledTime - lastInput > 3f) sequencePosition = cornerTaps = 0;

            // Plaintext activation sequences are strictly Editor/Development-only.
            if (IsEditorOrDevelopmentEnvironment() && !string.IsNullOrEmpty(unlockSequence))
            {
                string text = ConsoleInputBackend.ReadActivationText();
                if (!string.IsNullOrEmpty(text))
                {
                    lastInput = Time.unscaledTime;
                    if (FeedHiddenInput(text)) { Toggle(); return; }
                }
            }
            ReadHiddenCorner();
        }

        private void ReadHiddenCorner()
        {
            if (Time.unscaledTime - lastInput > 3f) cornerTaps = 0;
            if (hiddenCornerTaps == 0 || !ConsoleInputBackend.TryReadActivationPointer(out Vector2 point)) return;
            if (point.x > Screen.width * hiddenCornerSize || point.y < Screen.height * (1 - hiddenCornerSize)) { cornerTaps = 0; return; }
            lastInput = Time.unscaledTime;
            if (++cornerTaps >= hiddenCornerTaps)
            {
                cornerTaps = 0;
                TriggerHiddenAccess();
            }
        }

        private IConsoleAccessGate ResolveGate() => host ? host.AccessGate : ConsoleAccess.Current;

        private void SubscribeGate()
        {
            var gate = ResolveGate();
            if (ReferenceEquals(subscribedGate, gate)) return;
            if (subscribedGate != null) subscribedGate.Changed -= HandleGateChanged;
            subscribedGate = gate;
            if (subscribedGate != null) subscribedGate.Changed += HandleGateChanged;
        }

        private void HandleGateChanged(ConsoleAccessSnapshot snapshot)
        {
            if (!IsEditorOrDevelopmentEnvironment() && (snapshot == null || !snapshot.CanOpenConsole))
            {
                if (view && view.IsOpen) view.Close();
            }
            NotifyIfAccessChanged();
        }

        private void NotifyIfAccessChanged()
        {
            bool now = CanOpen;
            if (now == lastKnownAuthorized) return;
            lastKnownAuthorized = now;
            AccessChanged?.Invoke(now);
        }

        private static bool IsEditorOrDevelopmentEnvironment()
        {
            if (ConsoleAccessSession.SimulateReleaseBuildForTests)
                return false;
            return Application.isEditor || Debug.isDebugBuild;
        }

        private void OnDisable()
        {
            if (subscribedGate != null)
            {
                subscribedGate.Changed -= HandleGateChanged;
                subscribedGate = null;
            }
            if (activationDialog && activationDialog.IsOpen) activationDialog.Close();
            if (view) { view.Close(); view.KeyboardShortcutEnabled = previousShortcut; }
            if (host) host.SetReleaseAccessForSession(false);
            sequencePosition = cornerTaps = 0;
        }
    }
}
