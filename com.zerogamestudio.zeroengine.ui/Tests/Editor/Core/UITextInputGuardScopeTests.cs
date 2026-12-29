using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using ZeroEngine.UI;

namespace ZeroEngine.UI.Tests.Editor.Core
{
    public sealed class UITextInputGuardScopeTests
    {
        private GameObject rootGo;
        private EventSystem events;
        private EventSystem previousEventSystem;

        [SetUp]
        public void SetUp()
        {
            previousEventSystem = EventSystem.current;
            rootGo = new GameObject("UITextInputGuardScopeTests_Root", typeof(RectTransform), typeof(Canvas));
            var esGo = new GameObject("EventSystem", typeof(EventSystem));
            esGo.transform.SetParent(rootGo.transform, false);
            events = esGo.GetComponent<EventSystem>();
            events.sendNavigationEvents = true;
            if (EventSystem.current != events)
                typeof(EventSystem).GetMethod("OnEnable", BindingFlags.NonPublic | BindingFlags.Instance)?.Invoke(events, null);
            EventSystem.current = events;
        }

        [TearDown]
        public void TearDown()
        {
            UITextInputGuard.CompositionStringProvider = null;
            UITextInputGuard.SetRequireFocusForNavigation(events, false);
            UITextInputGuard.Release(events);
            if (events)
                typeof(EventSystem).GetMethod("OnDisable", BindingFlags.NonPublic | BindingFlags.Instance)?.Invoke(events, null);
            if (rootGo) Object.DestroyImmediate(rootGo);
            if (previousEventSystem) EventSystem.current = previousEventSystem;
        }

        [Test]
        public void MultiBinderRefCount_LobbyUnbindDoesNotUnlockWhileChatScopeIsActive()
        {
            var chatFieldGo = new GameObject("ChatInput", typeof(RectTransform), typeof(InputField));
            chatFieldGo.transform.SetParent(rootGo.transform, false);
            events.SetSelectedGameObject(chatFieldGo);

            var lobbyOwner = new object();
            var chatOwner = new object();

            // Simulate lobby binder syncing (legacy) AND acquiring its own scope, while chat binder holds an active scope.
            UITextInputGuard.SyncEventSystemNavigation(events);
            using var lobbyScope = UITextInputGuard.AcquireTextInputScope(events, lobbyOwner);
            var chatScope = UITextInputGuard.AcquireTextInputScope(events, chatOwner);
            try
            {
                Assert.That(events.sendNavigationEvents, Is.False);
                Assert.That(UITextInputGuard.GetActiveScopeCount(events), Is.EqualTo(2));

                // Lobby unbinds via BOTH legacy Release(events) and disposing its own scope.
                UITextInputGuard.Release(events);
                lobbyScope.Dispose();
                lobbyScope.Dispose(); // double-dispose must be idempotent and never touch chatScope!

                Assert.That(UITextInputGuard.GetActiveScopeCount(events), Is.EqualTo(1));
                Assert.That(events.sendNavigationEvents, Is.False,
                    "Lobby unbind must NOT unlock EventSystem navigation while Chat binder holds an active scope.");
            }
            finally
            {
                chatScope.Dispose();
            }

            Assert.That(UITextInputGuard.GetActiveScopeCount(events), Is.EqualTo(0));
            Assert.That(events.sendNavigationEvents, Is.True,
                "Disposing the last active text input scope must restore EventSystem navigation.");
        }

        [Test]
        public void OwnerScopedSyncAndRelease_IsolatesEachBinderIndependently()
        {
            var inputGo = new GameObject("Field", typeof(RectTransform), typeof(InputField));
            inputGo.transform.SetParent(rootGo.transform, false);
            events.SetSelectedGameObject(inputGo);

            var binderA = new object();
            var binderB = new object();

            Assert.That(UITextInputGuard.SyncEventSystemNavigation(events, binderA), Is.True);
            Assert.That(UITextInputGuard.SyncEventSystemNavigation(events, binderA), Is.True); // idempotent per owner
            Assert.That(UITextInputGuard.SyncEventSystemNavigation(events, binderB), Is.True);
            Assert.That(UITextInputGuard.GetActiveScopeCount(events), Is.EqualTo(2));
            Assert.That(events.sendNavigationEvents, Is.False);

            UITextInputGuard.Release(events, binderA);
            Assert.That(UITextInputGuard.GetActiveScopeCount(events), Is.EqualTo(1));
            Assert.That(events.sendNavigationEvents, Is.False);

            UITextInputGuard.Release(events, binderB);
            Assert.That(UITextInputGuard.GetActiveScopeCount(events), Is.EqualTo(0));
            Assert.That(events.sendNavigationEvents, Is.True);
        }

        [Test]
        public void TextInputSubmitGuard_ImeCommitFrameSuppressesSubmit_NextFrameAllowsSubmit()
        {
            var guard = new TextInputSubmitGuard();
            guard.BeginEditSession();

            // Frame 10: actively composing Pinyin "ni".
            guard.ObserveComposition("ni", frameCount: 10);
            Assert.That(guard.IsComposing, Is.True);
            Assert.That(guard.ShouldSuppressSubmitForIme(frameCount: 10), Is.True);
            Assert.That(guard.TryConsumeSubmit(TextInputEndReason.SubmitKey, frameCount: 10, monotonicSeconds: 1.0, currentComposition: "ni"), Is.False);

            // Frame 11: user presses Enter to commit IME candidate -> compositionString becomes "" on commit frame.
            Assert.That(guard.TryConsumeSubmit(TextInputEndReason.SubmitKey, frameCount: 11, monotonicSeconds: 1.016, currentComposition: string.Empty), Is.False,
                "Enter used to commit IME candidate must NOT submit the message on the commit frame.");
            Assert.That(guard.LastImeCommitFrame, Is.EqualTo(11));

            // Frame 12: user presses Enter again to actually send the committed text -> allowed!
            Assert.That(guard.TryConsumeSubmit(TextInputEndReason.SubmitKey, frameCount: 12, monotonicSeconds: 1.100, currentComposition: string.Empty), Is.True);
        }

        [Test]
        public void TextInputSubmitGuard_MobileDonePlusLostFocus_SubmitsOnceAndCanceledSuppressesAll()
        {
            var guard = new TextInputSubmitGuard(mobileDedupWindowSeconds: 0.25);

            // Case 1: Mobile Done + LostFocus + duplicate SubmitKey -> exactly ONE submit.
            guard.BeginEditSession();
            Assert.That(TextInputSubmitGuard.FromTouchScreenKeyboardStatus(TouchScreenKeyboard.Status.Done),
                Is.EqualTo(TextInputEndReason.KeyboardDone));
            Assert.That(guard.TryConsumeSubmit(TextInputEndReason.KeyboardDone, frameCount: 20, monotonicSeconds: 2.0, currentComposition: string.Empty), Is.True);
            Assert.That(guard.TryConsumeSubmit(TextInputEndReason.LostFocus, frameCount: 20, monotonicSeconds: 2.0, currentComposition: string.Empty), Is.False);
            Assert.That(guard.TryConsumeSubmit(TextInputEndReason.SubmitKey, frameCount: 20, monotonicSeconds: 2.0, currentComposition: string.Empty), Is.False);
            Assert.That(guard.TryConsumeSubmit(TextInputEndReason.SubmitKey, frameCount: 21, monotonicSeconds: 2.02, currentComposition: string.Empty), Is.False);
            Assert.That(guard.TryConsumeSubmit(TextInputEndReason.KeyboardDone, frameCount: 22, monotonicSeconds: 2.5, currentComposition: string.Empty), Is.False);

            // Case 2: Mobile Canceled suppresses all trailing callbacks until a fresh edit session begins.
            guard.BeginEditSession();
            Assert.That(TextInputSubmitGuard.FromTouchScreenKeyboardStatus(TouchScreenKeyboard.Status.Canceled),
                Is.EqualTo(TextInputEndReason.KeyboardCanceled));
            Assert.That(guard.TryConsumeSubmit(TextInputEndReason.KeyboardCanceled, frameCount: 30, monotonicSeconds: 3.0, currentComposition: string.Empty), Is.False);
            Assert.That(guard.IsSessionCanceled, Is.True);
            Assert.That(guard.TryConsumeSubmit(TextInputEndReason.LostFocus, frameCount: 30, monotonicSeconds: 3.01, currentComposition: string.Empty), Is.False);
            Assert.That(guard.TryConsumeSubmit(TextInputEndReason.SubmitKey, frameCount: 31, monotonicSeconds: 3.02, currentComposition: string.Empty), Is.False);

            // Fresh edit session clears canceled state and permits submit.
            guard.BeginEditSession();
            Assert.That(guard.IsSessionCanceled, Is.False);
            Assert.That(guard.TryConsumeSubmit(TextInputEndReason.KeyboardDone, frameCount: 40, monotonicSeconds: 4.0, currentComposition: string.Empty), Is.True);
        }

        [Test]
        public void CompositionStringProvider_DrivesLiveImeChecksAndClearsOnDomainReloadReset()
        {
            string liveComposition = "nihao";
            UITextInputGuard.CompositionStringProvider = _ => liveComposition;

            Assert.That(UITextInputGuard.GetCompositionString(events), Is.EqualTo("nihao"));
            Assert.That(UITextInputGuard.IsComposingIme(events), Is.True);

            var guard = new TextInputSubmitGuard();
            guard.ObserveComposition(events);
            Assert.That(guard.IsComposing, Is.True);

            liveComposition = string.Empty;
            Assert.That(UITextInputGuard.IsComposingIme(events), Is.False);

            // Simulate SubsystemRegistration static reset and ensure provider hook is cleared.
            var resetMethod = typeof(UITextInputGuard).GetMethod(
                "ResetStaticState",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            Assert.IsNotNull(resetMethod);
            resetMethod.Invoke(null, null);
            Assert.That(UITextInputGuard.CompositionStringProvider, Is.Null);
        }
    }
}
