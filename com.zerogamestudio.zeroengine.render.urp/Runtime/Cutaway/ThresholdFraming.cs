using System;
using UnityEngine;

namespace ZeroEngine.Render.Urp.Cutaway
{
    /// <summary>
    /// 为两台逻辑机位匹配同一个世界锚点和竖直参考线的投影。
    /// 通过平移新镜头解算构图，不移动角色或缩放贴图。只适用对称的透视视锥。
    /// </summary>
    public sealed class ThresholdFraming
    {
        private const float ReleaseTime = .468f;
        private Vector3 _residual;
        private Vector3 _projection;
        private bool _valid;
        private float _elapsed = ReleaseTime;
        public int Matches { get; private set; }

        // x,y 是以视口中心为原点的归一化坐标，z 是竖直参考线在视口上的高度。
        private static bool Project(Vector3 anchor, Vector3 up, float scale, float aspect, out Vector3 seat)
        {
            seat = default;
            if (anchor.z <= .1f || anchor.z + up.z <= .1f) return false;
            float y = anchor.y / anchor.z;
            float height = ((anchor.y + up.y) / (anchor.z + up.z) - y) / scale;
            if (height < .035f || height > .8f) return false;
            seat = new Vector3(anchor.x / (anchor.z * scale * aspect), y / scale, height);
            return Mathf.Abs(seat.x) < .55f && Mathf.Abs(seat.y) < .55f;
        }

        public void Compose(bool handoff, Vector3 anchor, float referenceHeight, float fieldOfView, float aspect,
            float deltaTime, ref Vector3 eye, ref Vector3 aim)
        {
            if (!float.IsFinite(fieldOfView) || fieldOfView <= 0 || fieldOfView >= 179)
                throw new ArgumentOutOfRangeException(nameof(fieldOfView));
            if (!float.IsFinite(referenceHeight) || referenceHeight <= 0)
                throw new ArgumentOutOfRangeException(nameof(referenceHeight));
            if (!float.IsFinite(aspect) || aspect <= 0) throw new ArgumentOutOfRangeException(nameof(aspect));
            if (!float.IsFinite(deltaTime) || deltaTime < 0) throw new ArgumentOutOfRangeException(nameof(deltaTime));
            Vector3 forward = aim - eye;
            if (forward.sqrMagnitude < .0001f || Vector3.Cross(Vector3.up, forward).sqrMagnitude < .0001f)
            {
                Reset();
                return;
            }

            var rotation = Quaternion.LookRotation(forward, Vector3.up);
            var inv = Quaternion.Inverse(rotation);
            var up = inv * (Vector3.up * referenceHeight);
            float scale = 2f * Mathf.Tan(.5f * Mathf.Deg2Rad * fieldOfView);
            if (handoff && _valid)
            {
                // 解 (y+uY)/(z+uZ) - y/z = 参考线高度 * scale。
                float slope = _projection.y * scale;
                float z = (up.y - slope * up.z) / (_projection.z * scale) - up.z;
                var desired = new Vector3(_projection.x * scale * aspect * z, slope * z, z);
                var offset = anchor - rotation * desired - eye;
                if (z > .15f && offset.sqrMagnitude <= 16f)
                {
                    _residual = offset;
                    _elapsed = 0;
                    Matches++;
                }
                else Reset();
            }
            else _elapsed = Mathf.Min(ReleaseTime, _elapsed + deltaTime);

            if (_elapsed < ReleaseTime)
            {
                float k = Mathf.SmoothStep(1, 0, _elapsed / ReleaseTime);
                eye += _residual * k;
                aim += _residual * k;
            }
            _valid = Project(inv * (anchor - eye), up, scale, aspect, out _projection);
        }

        public void Reset()
        {
            _valid = false;
            _residual = Vector3.zero;
            _elapsed = ReleaseTime;
        }
    }
}
