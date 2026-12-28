using System;
using UnityEngine;

namespace ZeroEngine.Render.Urp.Cutaway
{
    /// <summary>
    /// 跟踪一个门洞。输入为门口局部米制坐标，朝向室内为正。
    /// 触发器与地点归属仍由世界系统决定。镜头、开门和剖面各有自己的速度。
    /// </summary>
    public sealed class DoorwayTransition
    {
        private readonly CutawayTransitionKernel _leaf = new CutawayTransitionKernel(0f);
        private readonly float _halfWidth;
        private readonly float _lead;
        private float _revealVelocity;
        private float _cameraVelocity;
        private bool _opening;
        private float _weatherVelocity;

        public float Door => _leaf.CurrentVisibility;
        public float Reveal { get; private set; }
        public float CameraWeight { get; private set; }
        public float Cover { get; private set; }
        public bool Active => _opening || _leaf.IsTransitioning || Door > 0 || Reveal > 0 || CameraWeight > 0 || Cover > 0;

        public DoorwayTransition(float halfWidth, float lead)
        {
            if (!float.IsFinite(halfWidth) || halfWidth <= 0f) throw new ArgumentOutOfRangeException(nameof(halfWidth));
            if (!float.IsFinite(lead) || lead <= 0f) throw new ArgumentOutOfRangeException(nameof(lead));
            _halfWidth = halfWidth;
            _lead = lead;
        }

        public void Advance(float lateral, float depth, bool occupied, float deltaTime)
        {
            if (!float.IsFinite(lateral)) throw new ArgumentOutOfRangeException(nameof(lateral));
            if (!float.IsFinite(depth)) throw new ArgumentOutOfRangeException(nameof(depth));
            if (!float.IsFinite(deltaTime) || deltaTime < 0f) throw new ArgumentOutOfRangeException(nameof(deltaTime));
            if (deltaTime == 0f) return;

            float across = Mathf.Abs(lateral) / _halfWidth;
            float forward = depth / _lead;
            bool aligned = across < (_opening ? 1.63f : 1.24f);
            bool near = forward >= (_opening ? -1.006f : -.862f) && forward < .43f;
            bool open = occupied || (aligned && near);
            if (open != _opening)
            {
                _opening = open;
                float goal = open ? 1f : 0f;
                float duration = (open ? .509f : .647f) * Mathf.Sqrt(Mathf.Abs(goal - Door));
                _leaf.Retarget(goal, duration, CutawayTransitionStyle.SineEaseInOut);
            }
            _leaf.Advance(deltaTime);
            // 擦过门边不引起推镜。掉头时保留先前的速度，没有中间的重置帧。
            float aim = occupied ? 1f : 1f - Ease(.84f, 1.45f, across);
            if (!occupied && forward > .43f) aim = 0f;
            // 视线徐徐穿过门洞，推进量不再同时作为整片门脸的透明度。
            // 以米制区间合成三个连续控制量，折返时保留速度。屋内停在门槛边也保留室外的一角。
            float goalReveal = aim * Span(-1f, .301f, forward);
            float goalCamera = aim * Span(-.982f, .51f, forward);
            float canopy = aim * Span(-.552f, .034f, forward);
            Reveal = Damp(Reveal, goalReveal, ref _revealVelocity, .14f, 1.94f, deltaTime);
            CameraWeight = Damp(CameraWeight, goalCamera, ref _cameraVelocity, .337f, .982f, deltaTime);
            Cover = Damp(Cover, canopy, ref _weatherVelocity, .143f, 2.73f, deltaTime);
        }

        private static float Span(float low, float high, float value)
        {
            float t = Mathf.InverseLerp(low, high, value);
            // 两端留短的加减速区，其余时间尽量匀速，避免重复缓动造成中途突变。
            const float k = .24f;
            if (t < k) return t * t * (.5f / (k * (1f - k)));
            if (t > 1 - k) return 1 - (1 - t) * (1 - t) * (.5f / (k * (1 - k)));
            return (t - .5f * k) / (1 - k);
        }

        /// <summary>
        /// 人物与镜头到门平面的有符号距离。当平面还在两者之间时持续让出视线，
        /// 直到较近的一端也完全离开内圈才开始恢复。双向通行使用同一条曲线。
        /// </summary>
        public static float Sightline(float subject, float camera, float inner, float outer)
        {
            if (!float.IsFinite(subject) || !float.IsFinite(camera))
                throw new ArgumentException("Invalid sightline.");
            if (!float.IsFinite(inner) || !float.IsFinite(outer) || inner < 0 || outer <= inner)
                throw new ArgumentOutOfRangeException(nameof(outer));
            float distance = Mathf.Max(0f, Mathf.Max(Mathf.Min(subject, camera), -Mathf.Max(subject, camera)));
            return 1f - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(inner, outer, distance));
        }

        public void Reset()
        {
            _opening = false;
            _leaf.Reset(0);
            Cover = _weatherVelocity = CameraWeight = Reveal = _revealVelocity = _cameraVelocity = 0f;
        }

        private static float Ease(float a, float b, float t)
        {
            t = Mathf.InverseLerp(a, b, t);
            return Mathf.Clamp01(t * t * t * (10f + t * (6f * t - 15f)));
        }

        private static float Damp(float at, float to, ref float speed, float time, float limit, float dt)
        {
            float next = Mathf.SmoothDamp(at, to, ref speed, time, limit, dt);
            if (Mathf.Abs(next - to) <= .00021f && Mathf.Abs(speed) <= .003f)
            {
                speed = 0f;
                return to;
            }
            return Mathf.Clamp01(next);
        }
    }
}
