using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;

namespace ZeroEngine.Tweening
{
    /// <summary>
    /// Native ZeroEngine tweening facade backed by <see cref="ZeroTweenScheduler"/>.
    /// Zero external dependencies, zero per-tween heap allocations for built-in Unity targets.
    /// </summary>
    public static class ZeroTween
    {
        public static int ActiveCount => ZeroTweenScheduler.ActiveCount;

        public static ZeroTweenHandle Delay(float duration, Action onComplete, object target = null)
            => ZeroTweenScheduler.ScheduleDelay(duration, onComplete, target);

        public static ZeroTweenHandle To(float from, float to, float duration, Action<float> setter, object target = null)
            => ZeroTweenScheduler.ScheduleFloat(from, to, duration, setter, target);

        public static ZeroTweenHandle To(Vector2 from, Vector2 to, float duration, Action<Vector2> setter, object target = null)
            => ZeroTweenScheduler.ScheduleVector2(from, to, duration, setter, target);

        public static ZeroTweenHandle To(Vector3 from, Vector3 to, float duration, Action<Vector3> setter, object target = null)
            => ZeroTweenScheduler.ScheduleVector3(from, to, duration, setter, target);

        public static ZeroTweenHandle To(Color from, Color to, float duration, Action<Color> setter, object target = null)
            => ZeroTweenScheduler.ScheduleColor(from, to, duration, setter, target);

        public static int KillTarget(object target, bool complete = false)
            => ZeroTweenScheduler.KillTarget(target, complete);

        public static void KillAll(bool complete = false)
            => ZeroTweenScheduler.KillAll(complete);

        public static Task WhenAllAsync(ZeroTweenHandle a, ZeroTweenHandle b, CancellationToken cancellationToken = default)
            => Task.WhenAll(a.AwaitAsync(cancellationToken), b.AwaitAsync(cancellationToken));

        public static Task WhenAllAsync(ZeroTweenHandle a, ZeroTweenHandle b, ZeroTweenHandle c, CancellationToken cancellationToken = default)
            => Task.WhenAll(a.AwaitAsync(cancellationToken), b.AwaitAsync(cancellationToken), c.AwaitAsync(cancellationToken));

        public static Task WhenAllAsync(CancellationToken cancellationToken, params ZeroTweenHandle[] handles)
        {
            if (handles == null || handles.Length == 0)
                return Task.CompletedTask;
            var tasks = new Task[handles.Length];
            for (int i = 0; i < handles.Length; i++)
                tasks[i] = handles[i].AwaitAsync(cancellationToken);
            return Task.WhenAll(tasks);
        }
    }

    /// <summary>
    /// Zero-closure Unity component extension methods for <see cref="ZeroTween"/>.
    /// </summary>
    public static class ZeroTweenExtensions
    {
        public static ZeroTweenHandle ZeroFade(this CanvasGroup target, float endAlpha, float duration)
            => ZeroTweenScheduler.ScheduleCanvasGroupAlpha(target, endAlpha, duration);

        public static ZeroTweenHandle ZeroScale(this Transform target, Vector3 endScale, float duration)
            => ZeroTweenScheduler.ScheduleTransformScale(target, endScale, duration);

        public static ZeroTweenHandle ZeroScale(this Transform target, float endUniformScale, float duration)
            => ZeroTweenScheduler.ScheduleTransformScale(target, Vector3.one * endUniformScale, duration);

        public static ZeroTweenHandle ZeroMove(this Transform target, Vector3 endPosition, float duration)
            => ZeroTweenScheduler.ScheduleTransformMove(target, endPosition, duration, local: false);

        public static ZeroTweenHandle ZeroLocalMove(this Transform target, Vector3 endLocalPosition, float duration)
            => ZeroTweenScheduler.ScheduleTransformMove(target, endLocalPosition, duration, local: true);

        public static ZeroTweenHandle ZeroPunchScale(this Transform target, Vector3 punch, float duration, int vibrato = 10, float elasticity = 0.5f)
            => ZeroTweenScheduler.ScheduleTransformPunchScale(target, punch, duration, vibrato, elasticity);

        public static ZeroTweenHandle ZeroAnchorPos(this RectTransform target, Vector2 endPosition, float duration)
            => ZeroTweenScheduler.ScheduleRectAnchorPos(target, endPosition, duration);

        public static ZeroTweenHandle ZeroColor(this Graphic target, Color endColor, float duration)
            => ZeroTweenScheduler.ScheduleGraphicColor(target, endColor, duration);

        public static int ZeroKillTweens(this Component target, bool complete = false)
            => target == null ? 0 : ZeroTweenScheduler.KillTarget(target, complete);
    }
}
