using System;
using System.Collections.Generic;
using UnityEngine;
using ZeroEngine.Console.Security;
using ZeroEngine.Console.Unity;

namespace ZeroEngine.Console.UI
{
    /// <summary>
    /// Shared Editor/Development console access and Release QA activation controller.
    /// In Release builds, hidden gestures NEVER bypass retail authentication: when locked on retail
    /// they open the standalone masked ConsoleTicketActivationDialog instead of granting direct access.
    /// On a verified Tier 2 trusted private channel configured with RequirePasscodeOnPrivateChannel,
    /// an explicit project-supplied passcode can unlock that channel cleanly without hardcoding secrets.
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
        private ConsoleSequenceMatcher<char> editorUnlockMatcher;
        private ConsoleSequenceMatcher<char> privateChannelTextMatcher;
        private ConsoleSequenceMatcher<KeyCode> privateChannelKeyMatcher;
        private Func<bool> privateChannelCanListen;
        private Action privateChannelOnUnlocked;
        private bool privateChannelTaintOnUnlock = true;
        private bool privateChannelOpenOnUnlock;
        private float privateChannelInputTimeoutSeconds = 3f;
        private bool wasListeningPrivatePasscode;
        private readonly List<KeyCode> activationKeysBuffer = new List<KeyCode>(8);
        private int cornerTaps;
        private float lastInput;
        private float lastPrivateChannelInput;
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
            if ((sequence?.Length ?? 0) > ConsoleSequenceMatcher.DefaultMaxSequenceLength || cornerTapCount < 0 || cornerTapCount > 12)
                throw new ArgumentOutOfRangeException(nameof(sequence));
            // In Release builds, Editor/Dev plaintext unlock sequences are ignored; only tap-count configures the activation modal trigger.
            unlockSequence = IsEditorOrDevelopmentEnvironment() ? (sequence ?? string.Empty) : string.Empty;
            hiddenCornerTaps = cornerTapCount;
            cornerTaps = 0;
            PrepareSequence();
        }

        /// <summary>
        /// Configures a project-supplied text passcode for verified Tier 2 private QA channels
        /// (only active when the bound IConsoleAccessGate reports IsPrivateChannelPasscodeRequired == true).
        /// Retail/public/beta/demo/unverified builds always remain strictly fail-closed and ignore this passcode.
        /// </summary>
        public void ConfigurePrivateChannelPasscode(
            string sequence,
            Func<bool> canListen = null,
            Action onUnlocked = null,
            bool taintOnUnlock = true,
            bool openConsoleOnUnlock = false,
            bool ignoreCase = false,
            float inputTimeoutSeconds = 3f)
        {
            if ((sequence?.Length ?? 0) > ConsoleSequenceMatcher.DefaultMaxSequenceLength)
                throw new ArgumentOutOfRangeException(nameof(sequence));

            privateChannelTextMatcher = string.IsNullOrEmpty(sequence)
                ? null
                : ConsoleSequenceMatcher.ForString(sequence, ignoreCase);
            privateChannelKeyMatcher = null;
            privateChannelCanListen = canListen;
            privateChannelOnUnlocked = onUnlocked;
            privateChannelTaintOnUnlock = taintOnUnlock;
            privateChannelOpenOnUnlock = openConsoleOnUnlock;
            privateChannelInputTimeoutSeconds = Mathf.Clamp(inputTimeoutSeconds, 0.5f, 30f);
            ResetPrivateChannelListening();
        }

        /// <summary>
        /// Configures a project-supplied key sequence (supporting arrows/function keys as well as letters/digits)
        /// for verified Tier 2 private QA channels when RequirePasscodeOnPrivateChannel is enabled.
        /// Retail/public/beta/demo/unverified builds always remain strictly fail-closed and ignore this passcode.
        /// </summary>
        public void ConfigurePrivateChannelKeyPasscode(
            IReadOnlyList<KeyCode> keySequence,
            Func<bool> canListen = null,
            Action onUnlocked = null,
            bool taintOnUnlock = true,
            bool openConsoleOnUnlock = false,
            float inputTimeoutSeconds = 3f)
        {
            if (keySequence != null && keySequence.Count > ConsoleSequenceMatcher.DefaultMaxSequenceLength)
                throw new ArgumentOutOfRangeException(nameof(keySequence));

            privateChannelKeyMatcher = keySequence == null || keySequence.Count == 0
                ? null
                : new ConsoleSequenceMatcher<KeyCode>(keySequence);
            privateChannelTextMatcher = null;
            privateChannelCanListen = canListen;
            privateChannelOnUnlocked = onUnlocked;
            privateChannelTaintOnUnlock = taintOnUnlock;
            privateChannelOpenOnUnlock = openConsoleOnUnlock;
            privateChannelInputTimeoutSeconds = Mathf.Clamp(inputTimeoutSeconds, 0.5f, 30f);
            ResetPrivateChannelListening();
        }

        public void ClearPrivateChannelPasscode()
        {
            privateChannelTextMatcher = null;
            privateChannelKeyMatcher = null;
            privateChannelCanListen = null;
            privateChannelOnUnlocked = null;
            ResetPrivateChannelListening();
        }

        private void ResetPrivateChannelListening()
        {
            privateChannelTextMatcher?.Reset();
            privateChannelKeyMatcher?.Reset();
            if (wasListeningPrivatePasscode)
            {
                wasListeningPrivatePasscode = false;
                ConsoleInputBackend.ClearActivationText();
            }
        }

        private void PrepareSequence()
        {
            if (unlockSequence.Length > ConsoleSequenceMatcher.DefaultMaxSequenceLength)
                throw new InvalidOperationException("Unlock sequence exceeds its bound.");
            editorUnlockMatcher = string.IsNullOrEmpty(unlockSequence)
                ? null
                : ConsoleSequenceMatcher.ForString(unlockSequence);
        }

        public bool FeedHiddenInput(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;

            if (IsEditorOrDevelopmentEnvironment())
            {
                if (editorUnlockMatcher == null) return false;
                foreach (char character in text)
                {
                    if (!editorUnlockMatcher.Advance(character)) continue;
                    Unlock();
                    return true;
                }
                return false;
            }

            // Release build: strictly gated to verified Tier 2 private channel awaiting passcode.
            if (!CanAcceptPrivateChannelPasscode(out var gate) || privateChannelTextMatcher == null)
                return false;

            foreach (char character in text)
            {
                if (!privateChannelTextMatcher.Advance(character)) continue;
                return CompletePrivateChannelPasscodeUnlock(gate);
            }
            return false;
        }

        public bool FeedPrivateChannelKey(KeyCode key)
        {
            if (key == KeyCode.None || IsEditorOrDevelopmentEnvironment())
                return false;
            if (!CanAcceptPrivateChannelPasscode(out var gate) || privateChannelKeyMatcher == null)
                return false;
            if (!privateChannelKeyMatcher.Advance(key))
                return false;
            return CompletePrivateChannelPasscodeUnlock(gate);
        }

        private bool CanAcceptPrivateChannelPasscode(out IConsoleAccessGate gate)
        {
            gate = ResolveGate();
            if (gate == null || !gate.Current.IsPrivateChannelPasscodeRequired)
                return false;
            return privateChannelCanListen == null || privateChannelCanListen();
        }

        private bool CompletePrivateChannelPasscodeUnlock(IConsoleAccessGate gate)
        {
            if (gate == null || !gate.UnlockPrivateChannelWithPasscode(privateChannelTaintOnUnlock))
                return false;
            ResetPrivateChannelListening();
            NotifyIfAccessChanged();
            privateChannelOnUnlocked?.Invoke();
            if (privateChannelOpenOnUnlock && CanOpen && view)
                view.Open();
            return true;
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
            editorUnlockMatcher?.Reset();
            ResetPrivateChannelListening();
            cornerTaps = 0;
            ResolveGate()?.Lock();
            if (host) host.SetReleaseAccessForSession(false);
            NotifyIfAccessChanged();
        }

        private void Update()
        {
            SubscribeGate();

            if (CanOpen)
            {
                if (wasListeningPrivatePasscode) ResetPrivateChannelListening();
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

            if (Time.unscaledTime - lastInput > 3f)
            {
                editorUnlockMatcher?.Reset();
                cornerTaps = 0;
            }

            bool hasPrivateMatcher = privateChannelKeyMatcher != null || privateChannelTextMatcher != null;
            if (hasPrivateMatcher && CanAcceptPrivateChannelPasscode(out _))
            {
                if (!wasListeningPrivatePasscode)
                {
                    wasListeningPrivatePasscode = true;
                    lastPrivateChannelInput = Time.unscaledTime;
                    privateChannelTextMatcher?.Reset();
                    privateChannelKeyMatcher?.Reset();
                    // Discard any activation text accumulated before canListen() became true.
                    ConsoleInputBackend.ClearActivationText();
                }
                else if (Time.unscaledTime - lastPrivateChannelInput > privateChannelInputTimeoutSeconds)
                {
                    privateChannelTextMatcher?.Reset();
                    privateChannelKeyMatcher?.Reset();
                }

                if (privateChannelKeyMatcher != null)
                {
                    ConsoleInputBackend.ReadActivationKeys(activationKeysBuffer);
                    if (activationKeysBuffer.Count > 0)
                    {
                        lastPrivateChannelInput = Time.unscaledTime;
                        for (int i = 0; i < activationKeysBuffer.Count; i++)
                        {
                            if (FeedPrivateChannelKey(activationKeysBuffer[i])) return;
                        }
                    }
                }
                else if (privateChannelTextMatcher != null)
                {
                    string text = ConsoleInputBackend.ReadActivationText();
                    if (!string.IsNullOrEmpty(text))
                    {
                        lastPrivateChannelInput = Time.unscaledTime;
                        if (FeedHiddenInput(text)) return;
                    }
                }
            }
            else if (wasListeningPrivatePasscode)
            {
                ResetPrivateChannelListening();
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
                if (snapshot == null || !snapshot.IsPrivateChannelPasscodeRequired)
                    ResetPrivateChannelListening();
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
            editorUnlockMatcher?.Reset();
            ResetPrivateChannelListening();
            cornerTaps = 0;
        }
    }
}
