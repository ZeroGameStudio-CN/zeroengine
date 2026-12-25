using System;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.Inspector
{
    // The Editor has one shared preview transport. Never take over a busy transport or
    // issue StopAllPreviewClips. Seeking to the last sample ends our non-looping clip.
    internal static class InspectorAudioPreview
    {
        private const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly Type Util = typeof(AudioImporter).Assembly.GetType("UnityEditor.AudioUtil")
            ?? typeof(UnityEditor.Editor).Assembly.GetType("UnityEditor.AudioUtil");
        private static readonly FieldInfo NativeOwner = Util?.Assembly.GetType("UnityEditor.AudioClipInspector")
            ?.GetField("s_PlayingInstance", Static);
        private static readonly Action<AudioClip, int, bool> StartClip = Bind<Action<AudioClip, int, bool>>(
            "PlayPreviewClip", typeof(AudioClip), typeof(int), typeof(bool));
        private static readonly Action<AudioClip, int> Seek = Bind<Action<AudioClip, int>>(
            "SetPreviewClipSamplePosition", typeof(AudioClip), typeof(int));
        private static readonly Func<AudioClip, int> Samples = Bind<Func<AudioClip, int>>("GetSampleCount", typeof(AudioClip));
        private static readonly Func<bool> IsRunning = Bind<Func<bool>>("IsPreviewClipPlaying");
        private static readonly Func<float> ReadPosition = Bind<Func<float>>("GetPreviewClipPosition");

        private static T Bind<T>(string name, params Type[] parameters) where T : Delegate
        {
            var method = Util?.GetMethod(name, Static, null, parameters, null);
            return method == null ? null : Delegate.CreateDelegate(typeof(T), method, false) as T;
        }

        private static AudioClip active;
        private static object previousOwner;
        private static double lastDraw;
        private static float lastPosition;
        private static EditorWindow window;

        internal static bool Available => StartClip != null && Seek != null && Samples != null && IsRunning != null &&
            ReadPosition != null && NativeOwner != null && !EditorApplication.isPlayingOrWillChangePlaymode;
        internal static bool Playing => active && IsRunning() && ReferenceEquals(previousOwner, NativeOwner.GetValue(null));
        internal static bool Busy => Available && !active && IsRunning();
        internal static float Position => Playing ? ReadPosition() : 0f;

        internal static bool IsPlaying(AudioClip clip)
        {
            if (active != clip || !Playing) return false;
            if (Event.current.type == EventType.Repaint)
            {
                lastDraw = EditorApplication.timeSinceStartup;
                HandleUtility.Repaint();
            }
            return true;
        }

        internal static void Play(AudioClip clip, float fraction)
        {
            if (!Available || !clip || clip.length <= 0) return;
            int count = Samples(clip);
            if (count <= 0) return;
            int sample = Mathf.Clamp(Mathf.RoundToInt(fraction * count), 0, count - 1);
            if (Playing && active == clip)
            {
                Seek(clip, sample);
                lastPosition = 0;
                return;
            }
            Stop();
            if (IsRunning()) return;
            previousOwner = NativeOwner.GetValue(null);
            StartClip(clip, sample, false);
            active = clip;
            window = EditorWindow.mouseOverWindow ? EditorWindow.mouseOverWindow : EditorWindow.focusedWindow;
            lastDraw = EditorApplication.timeSinceStartup;
            lastPosition = 0;
            EditorApplication.update += Update;
            Selection.selectionChanged += Stop;
            AssemblyReloadEvents.beforeAssemblyReload += Stop;
            EditorApplication.quitting += Stop;
            HandleUtility.Repaint();
        }

        private static void Update()
        {
            if (!Playing) { Release(); return; }
            float position = ReadPosition();
            // An unrelated player can acquire the transport between two Editor ticks.
            if (position + .05f < lastPosition || position > active.length + .05f) { Release(); return; }
            lastPosition = position;
            if (!Available || EditorApplication.timeSinceStartup - lastDraw > 1.0) { Stop(); return; }
            if (window) window.Repaint();
        }

        internal static void Stop()
        {
            if (ReferenceEquals(active, null)) return;
            try
            {
                if (Playing) Seek(active, Mathf.Max(0, Samples(active) - 1));
            }
            finally { Release(); }
        }

        private static void Release()
        {
            EditorApplication.update -= Update;
            Selection.selectionChanged -= Stop;
            AssemblyReloadEvents.beforeAssemblyReload -= Stop;
            EditorApplication.quitting -= Stop;
            if (window) window.Repaint();
            window = null;
            active = null;
            previousOwner = null;
        }
    }
}
