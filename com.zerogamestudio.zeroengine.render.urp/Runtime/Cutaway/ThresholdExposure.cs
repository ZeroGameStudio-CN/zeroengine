using System;
using UnityEngine;

namespace ZeroEngine.Render.Urp.Cutaway
{
    /// <summary>
    /// 从一侧走到另一侧的镜头交接。仅响应已经确认的过门意图，不负责判定碰撞或装卸单元。
    /// 任意时刻只呈现一侧。到了曝光包络的顶点，才允许切换构图和可见集。
    /// </summary>
    public sealed class ThresholdExposure
    {
        private readonly float _stepIn, _stepOut, _settle, _clearance;
        private float _phase;
        private float _returnSeconds;
        private bool _highlight;
        private bool _crest;
        private float _stops;
        private float _standing;
        private bool _requested;
        public ThresholdExposure(float stepIn = .7f, float stepOut = .32f, float settleSeconds = .15f)
        {
            if (!float.IsFinite(stepIn) || stepIn <= 0) throw new ArgumentOutOfRangeException(nameof(stepIn));
            if (!float.IsFinite(stepOut) || stepOut <= 0) throw new ArgumentOutOfRangeException(nameof(stepOut));
            if (!float.IsFinite(settleSeconds) || settleSeconds <= 0)
                throw new ArgumentOutOfRangeException(nameof(settleSeconds));
            _stepIn = stepIn;
            _stepOut = stepOut;
            _settle = settleSeconds;
            _clearance = Mathf.Max(stepIn, stepOut) + .168f;
        }

        public bool Requested => _requested;

        public bool Inside { get; private set; }
        public bool Switching => _phase > 0f;
        public bool Changed { get; private set; }
        public bool Highlight => _highlight;
        public int Cuts { get; private set; }
        public float Weight => Smooth(_phase);
        public float Exposure => _stops * Weight;
        public float Compression => Smooth(Mathf.InverseLerp(.18f, .966f, _phase));

        /// <summary>
        /// 在共用的门槛区域，逻辑占用可先改变，镜头等迈出半步或短暂停稳再跟随。
        /// 探脚立即缩回不会触发闪烁。退出舆图时按当前占用重新判断。
        /// </summary>
        public void Approach(bool occupied, bool overview, float depth, float streetLight,
            float roomLight, float speed, float deltaTime)
        {
            Validate(streetLight, roomLight, speed, deltaTime);
            if (!float.IsFinite(depth)) throw new ArgumentOutOfRangeException(nameof(depth));
            if (deltaTime > 0)
            {
                if (overview)
                {
                    _requested = false;
                    _standing = 0;
                }
                else if (_requested != Inside && (occupied ? speed : -speed) < -.075f
                    && (occupied ? depth : -depth) < _clearance && occupied == _requested)
                {
                    // 已迈过第一步却在门扇间掉头。意图先于占用回退，旧镜头不做一次无意义的交接。
                    _requested = Inside;
                    _standing = 0;
                }
                else if (occupied == _requested) _standing = 0;
                else
                {
                    float penetration = occupied ? depth : -depth;
                    _standing = Mathf.Abs(speed) < .075f ? _standing + deltaTime : 0;
                    bool advancing = (occupied ? speed : -speed) >= -.075f;
                    if ((penetration >= (occupied ? _stepIn : _stepOut) && advancing)
                        || penetration >= _clearance || _standing >= _settle)
                    {
                        _requested = occupied;
                        _standing = 0;
                    }
                }
            }
            Apply(_requested, streetLight, roomLight, speed, deltaTime);
        }

        /// <param name="requestInterior">由宿主确认的目标侧。撤回请求不会导致补切镜头。</param>
        /// <param name="streetLight">门外明度，0 为夜，1 为日照。</param>
        /// <param name="roomLight">室内环境明度，0 到 1。</param>
        /// <param name="speed">沿门洞方向的速度，米每秒。只用于压缩奔跑时的过渡时间。</param>
        /// <param name="deltaTime">本次呈现时间，秒。</param>
        public void Advance(bool requestInterior, float streetLight, float roomLight, float speed, float deltaTime)
        {
            Validate(streetLight, roomLight, speed, deltaTime);
            if (deltaTime > 0)
            {
                _requested = requestInterior;
                _standing = 0;
            }
            Apply(requestInterior, streetLight, roomLight, speed, deltaTime);
        }

        private static void Validate(float streetLight, float roomLight, float speed, float deltaTime)
        {
            if (!float.IsFinite(streetLight) || !float.IsFinite(roomLight) || !float.IsFinite(speed))
                throw new ArgumentException("Invalid portal light or motion.");
            if (!float.IsFinite(deltaTime) || deltaTime < 0f) throw new ArgumentOutOfRangeException(nameof(deltaTime));
        }

        private void Apply(bool requestInterior, float streetLight, float roomLight, float speed, float deltaTime)
        {
            Changed = false;
            if (deltaTime == 0) return;

            // 回身时沿原来的曲线折返。遮光未退净之前，不中途改变明暗方向。
            bool crossing = requestInterior != Inside;
            if (!crossing && _phase == 0) return;
            float run = Smooth(Mathf.InverseLerp(3.05f, 5.28f, Mathf.Abs(speed)));
            if (crossing && _phase == 0)
            {
                float contrast = Mathf.Clamp01(streetLight) - Mathf.Clamp01(roomLight);
                float increase = requestInterior ? -contrast : contrast;
                _highlight = increase > .15f;
                float strength = Mathf.Clamp01(Mathf.Abs(increase) * 1.42f);
                _stops = _highlight ? Mathf.Lerp(.96f, 1.62f, strength) : Mathf.Lerp(-2.02f, -3.17f, strength);
                _returnSeconds = Mathf.Lerp(.387f, .469f, strength);
            }

            if (crossing)
            {
                float lift = requestInterior ? .254f : .229f;
                _phase = Mathf.MoveTowards(_phase, 1, deltaTime / Mathf.Lerp(lift, .145f, run));
                if (_phase < 1f) return;
                // 不跨帧跳过峰值。即使本次采样迟到，也会有一次全遮蔽下的完整渲染。
                Inside = requestInterior;
                Changed = _crest = true;
                Cuts++;
            }
            else
            {
                float seconds = _crest ? _returnSeconds : .185f;
                _phase = Mathf.MoveTowards(_phase, 0, deltaTime / seconds);
                if (_phase <= 0) _crest = false;
            }
        }

        private static float Smooth(float t) => t * t * (3f - 2f * t);
    }
}
