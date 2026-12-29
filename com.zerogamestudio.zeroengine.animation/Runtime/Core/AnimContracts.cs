using System;

namespace ZeroEngine.Animation.Core
{
    /// <summary>八向逻辑朝向（零引擎依赖，可与 ZE.Character.Exploration.Facing8 一一映射）。</summary>
    public enum AnimDirection8 : byte
    {
        North = 0,
        NorthEast = 1,
        East = 2,
        SouthEast = 3,
        South = 4,
        SouthWest = 5,
        West = 6,
        NorthWest = 7
    }

    /// <summary>动作支持的方向数量模式。</summary>
    public enum AnimDirectionMode : byte
    {
        Single = 1,
        Four = 4,
        Eight = 8
    }

    /// <summary>四向斜角平手时的优先轴。</summary>
    public enum AnimFourDirectionTieBreak : byte
    {
        Vertical = 0,
        Horizontal = 1
    }

    /// <summary>动作播放循环策略。</summary>
    public enum AnimLoopMode : byte
    {
        Loop = 0,
        Once = 1,
        HoldLast = 2
    }

    /// <summary>Base 层切换动作时的相位衔接策略。</summary>
    public enum AnimPhaseCarryMode : byte
    {
        ResetToZero = 0,
        CarryNormalizedPhase = 1
    }

    /// <summary>动画采样状态，缺失或占位必须显式暴露，绝不静默伪装。</summary>
    public enum AnimSampleStatus : byte
    {
        Ok = 0,
        Placeholder = 1,
        MissingClip = 2,
        MissingDirection = 3,
        EmptyLibrary = 4
    }

    /// <summary>Action 层动作结束原因，防止高优打断导致战斗异步协程死锁。</summary>
    public enum AnimEndReason : byte
    {
        Completed = 0,
        Interrupted = 1,
        Reset = 2,
        Disposed = 3
    }

    /// <summary>当前生效的播放仲裁层（ExternalOverride > Action > Base）。</summary>
    public enum AnimLayerKind : byte
    {
        Base = 0,
        Action = 1,
        ExternalOverride = 2
    }

    /// <summary>与漫反射图集配对的附加贴图语义。</summary>
    public enum AnimSecondaryMapKind : byte
    {
        Diffuse = 0,
        Normal = 1,
        Emission = 2,
        Mask = 3,
        Palette = 4
    }

    /// <summary>
    /// 稳定语义 ID（编译/导入期预计算 32-bit FNV-1a 哈希，运行时 O(1) 零 GC 比较）。
    /// </summary>
    public readonly struct AnimStableId : IEquatable<AnimStableId>
    {
        public static readonly AnimStableId None = default;

        public uint Hash { get; }
        public string Raw { get; }
        public bool IsValid => Hash != 0u;

        private AnimStableId(uint hash, string raw)
        {
            Hash = hash;
            Raw = raw ?? string.Empty;
        }

        public static AnimStableId From(string id)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                return None;
            }

            string normalized = id.Trim();
            uint hash = ComputeFnv1a32(normalized);
            // 极小概率哈希恰为 0 时抬升为 1，确保 0 专用于 None。
            if (hash == 0u)
            {
                hash = 1u;
            }

            return new AnimStableId(hash, normalized);
        }

        /// <summary>校验小写 ASCII 语义 ID（a-z, 0-9, '.', '_', '-'，首尾为字母或数字）。</summary>
        public static bool IsValidCanonicalId(string id)
        {
            if (string.IsNullOrEmpty(id))
            {
                return false;
            }

            if (!IsLowerAlphaNumeric(id[0]) || !IsLowerAlphaNumeric(id[id.Length - 1]))
            {
                return false;
            }

            for (int i = 0; i < id.Length; i++)
            {
                char c = id[i];
                if (!IsLowerAlphaNumeric(c) && c != '.' && c != '_' && c != '-')
                {
                    return false;
                }
            }

            return true;
        }

        public static uint ComputeFnv1a32(string value)
        {
            const uint OffsetBasis = 2166136261u;
            const uint Prime = 16777619u;
            uint hash = OffsetBasis;
            if (string.IsNullOrEmpty(value))
            {
                return 0u;
            }

            for (int i = 0; i < value.Length; i++)
            {
                hash ^= (byte)(value[i] & 0xFF);
                hash *= Prime;
                if (value[i] > 0xFF)
                {
                    hash ^= (byte)(value[i] >> 8);
                    hash *= Prime;
                }
            }

            return hash;
        }

        private static bool IsLowerAlphaNumeric(char c)
        {
            return (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9');
        }

        public bool Equals(AnimStableId other)
        {
            if (Hash != other.Hash)
            {
                return false;
            }

            if (string.IsNullOrEmpty(Raw) || string.IsNullOrEmpty(other.Raw))
            {
                return true;
            }

            return string.Equals(Raw, other.Raw, StringComparison.Ordinal);
        }

        public override bool Equals(object obj) => obj is AnimStableId other && Equals(other);
        public override int GetHashCode() => unchecked((int)Hash);
        public override string ToString() => string.IsNullOrEmpty(Raw) ? $"#{Hash:X8}" : Raw;

        public static bool operator ==(AnimStableId left, AnimStableId right) => left.Equals(right);
        public static bool operator !=(AnimStableId left, AnimStableId right) => !left.Equals(right);
    }

    /// <summary>内置高频语义通道常量，避免业务代码散落魔法字符串。</summary>
    public static class AnimKnownIds
    {
        public static readonly AnimStableId ClipIdle = AnimStableId.From("idle");
        public static readonly AnimStableId ClipWalk = AnimStableId.From("walk");
        public static readonly AnimStableId ClipRun = AnimStableId.From("run");
        public static readonly AnimStableId ClipBasicAttack = AnimStableId.From("attack.basic");
        public static readonly AnimStableId ClipGuard = AnimStableId.From("guard");
        public static readonly AnimStableId ClipHit = AnimStableId.From("hit");
        public static readonly AnimStableId ClipBreak = AnimStableId.From("break");
        public static readonly AnimStableId ClipDefeat = AnimStableId.From("defeat");
        public static readonly AnimStableId ClipInteract = AnimStableId.From("interact");

        public static readonly AnimStableId MarkerContact = AnimStableId.From("contact");
        public static readonly AnimStableId MarkerFootstep = AnimStableId.From("footstep");
        public static readonly AnimStableId WindowCancel = AnimStableId.From("window.cancel");
        public static readonly AnimStableId WindowHitbox = AnimStableId.From("window.hitbox");

        public static readonly AnimStableId ChannelBlink = AnimStableId.From("blink");
        public static readonly AnimStableId ChannelBow = AnimStableId.From("bow");
        public static readonly AnimStableId ChannelOpacity = AnimStableId.From("opacity");
        public static readonly AnimStableId ChannelFlash = AnimStableId.From("flash");
    }

    /// <summary>逐帧命名挂点定义（角色局部坐标，未镜像前原稿基准）。</summary>
    public readonly struct AnimSocketDef
    {
        public AnimStableId SocketId { get; }
        public float X { get; }
        public float Y { get; }
        public float RotationDeg { get; }

        public AnimSocketDef(AnimStableId socketId, float x, float y, float rotationDeg = 0f)
        {
            SocketId = socketId;
            X = x;
            Y = y;
            RotationDeg = rotationDeg;
        }
    }

    /// <summary>采样后的命名挂点（已根据当前方向 MirrorX 完成坐标与旋转镜像）。</summary>
    public readonly struct AnimSocketSample
    {
        public AnimStableId SocketId { get; }
        public float X { get; }
        public float Y { get; }
        public float RotationDeg { get; }
        public bool Mirrored { get; }

        public AnimSocketSample(AnimStableId socketId, float x, float y, float rotationDeg, bool mirrored)
        {
            SocketId = socketId;
            X = x;
            Y = y;
            RotationDeg = rotationDeg;
            Mirrored = mirrored;
        }
    }

    /// <summary>动作内时间点语义事件标记（命中、落脚、音效、特效等）。</summary>
    public readonly struct AnimMarkerDef
    {
        public AnimStableId MarkerId { get; }
        public double TimeSeconds { get; }
        public int FrameIndex { get; }
        public string Payload { get; }

        public AnimMarkerDef(AnimStableId markerId, double timeSeconds, int frameIndex, string payload = "")
        {
            MarkerId = markerId;
            TimeSeconds = timeSeconds;
            FrameIndex = frameIndex;
            Payload = payload ?? string.Empty;
        }
    }

    /// <summary>运行期被跨越触发的事件命中结果。</summary>
    public readonly struct AnimMarkerHit
    {
        public AnimStableId MarkerId { get; }
        public AnimStableId ClipId { get; }
        public double TimeSeconds { get; }
        public int FrameIndex { get; }
        public string Payload { get; }

        public AnimMarkerHit(AnimStableId markerId, AnimStableId clipId, double timeSeconds, int frameIndex, string payload)
        {
            MarkerId = markerId;
            ClipId = clipId;
            TimeSeconds = timeSeconds;
            FrameIndex = frameIndex;
            Payload = payload ?? string.Empty;
        }
    }

    /// <summary>持续型判定窗口 [StartSeconds, EndSeconds]（攻击判定、连段取消、霸体等）。</summary>
    public readonly struct AnimWindowDef
    {
        public AnimStableId WindowId { get; }
        public double StartSeconds { get; }
        public double EndSeconds { get; }

        public AnimWindowDef(AnimStableId windowId, double startSeconds, double endSeconds)
        {
            WindowId = windowId;
            StartSeconds = startSeconds;
            EndSeconds = endSeconds;
        }

        public bool Contains(double timeSeconds)
        {
            return timeSeconds >= StartSeconds && timeSeconds <= EndSeconds;
        }
    }

    /// <summary>单次确定性动画采样输出（零 GC 值类型，可直接投影到 Hero 或 GPU Crowd 后端）。</summary>
    public readonly struct AnimSampleResult
    {
        public AnimSampleStatus Status { get; }
        public AnimLayerKind ActiveLayer { get; }
        public AnimStableId ClipId { get; }
        public int ClipIndex { get; }
        public AnimDirection8 Direction { get; }
        public int FrameIndex { get; }
        public int CellCol { get; }
        public int CellRow { get; }
        public bool MirrorX { get; }
        public bool InvertNormalTangentX { get; }
        public double NormalizedTime { get; }
        public double ClipTimeSeconds { get; }
        public float RootDeltaX { get; }
        public float RootDeltaY { get; }
        public bool HasSecondaryNormal { get; }

        public bool IsValidFrame => Status == AnimSampleStatus.Ok || Status == AnimSampleStatus.Placeholder;

        public AnimSampleResult(
            AnimSampleStatus status,
            AnimLayerKind activeLayer,
            AnimStableId clipId,
            int clipIndex,
            AnimDirection8 direction,
            int frameIndex,
            int cellCol,
            int cellRow,
            bool mirrorX,
            bool invertNormalTangentX,
            double normalizedTime,
            double clipTimeSeconds,
            float rootDeltaX,
            float rootDeltaY,
            bool hasSecondaryNormal)
        {
            Status = status;
            ActiveLayer = activeLayer;
            ClipId = clipId;
            ClipIndex = clipIndex;
            Direction = direction;
            FrameIndex = frameIndex;
            CellCol = cellCol;
            CellRow = cellRow;
            MirrorX = mirrorX;
            InvertNormalTangentX = invertNormalTangentX;
            NormalizedTime = normalizedTime;
            ClipTimeSeconds = clipTimeSeconds;
            RootDeltaX = rootDeltaX;
            RootDeltaY = rootDeltaY;
            HasSecondaryNormal = hasSecondaryNormal;
        }

        public static AnimSampleResult Missing(AnimSampleStatus status, AnimLayerKind layer, AnimStableId clipId, AnimDirection8 direction)
        {
            return new AnimSampleResult(status, layer, clipId, -1, direction, 0, 0, 0, false, false, 0d, 0d, 0f, 0f, false);
        }
    }

    /// <summary>代次戳动作句柄，防止旧回调误识别或重入混淆。</summary>
    public readonly struct AnimActionHandle : IEquatable<AnimActionHandle>
    {
        public static readonly AnimActionHandle Invalid = default;

        public uint Generation { get; }
        public AnimStableId ClipId { get; }
        public bool IsValid => Generation != 0u;

        public AnimActionHandle(uint generation, AnimStableId clipId)
        {
            Generation = generation;
            ClipId = clipId;
        }

        public bool Equals(AnimActionHandle other) => Generation == other.Generation && ClipId == other.ClipId;
        public override bool Equals(object obj) => obj is AnimActionHandle other && Equals(other);
        public override int GetHashCode() => unchecked(((int)Generation * 397) ^ ClipId.GetHashCode());
        public static bool operator ==(AnimActionHandle left, AnimActionHandle right) => left.Equals(right);
        public static bool operator !=(AnimActionHandle left, AnimActionHandle right) => !left.Equals(right);
    }

    /// <summary>零 GC 延迟结束回执，供宿主在先派发 MarkerTriggered 后再按因果顺序派发 ActionEnded。</summary>
    public readonly struct AnimActionEndedNotice
    {
        public AnimActionHandle Handle { get; }
        public AnimEndReason Reason { get; }

        public AnimActionEndedNotice(AnimActionHandle handle, AnimEndReason reason)
        {
            Handle = handle;
            Reason = reason;
        }
    }

    /// <summary>零 GC 运行时诊断快照，用于工作台面板与测试断言。</summary>
    public readonly struct AnimDebugSnapshot
    {
        public AnimStableId BaseClipId { get; }
        public AnimStableId ActionClipId { get; }
        public bool HasExternalOverride { get; }
        public AnimLayerKind ActiveLayer { get; }
        public AnimSampleStatus Status { get; }
        public AnimDirection8 Direction { get; }
        public int CurrentFrameIndex { get; }
        public double ClockSeconds { get; }
        public double EffectiveSpeed { get; }
        public int ActiveSpeedLeaseCount { get; }
        public int MissingLookupCount { get; }
        public bool HasQueuedCancel { get; }

        public AnimDebugSnapshot(
            AnimStableId baseClipId,
            AnimStableId actionClipId,
            bool hasExternalOverride,
            AnimLayerKind activeLayer,
            AnimSampleStatus status,
            AnimDirection8 direction,
            int currentFrameIndex,
            double clockSeconds,
            double effectiveSpeed,
            int activeSpeedLeaseCount,
            int missingLookupCount,
            bool hasQueuedCancel)
        {
            BaseClipId = baseClipId;
            ActionClipId = actionClipId;
            HasExternalOverride = hasExternalOverride;
            ActiveLayer = activeLayer;
            Status = status;
            Direction = direction;
            CurrentFrameIndex = currentFrameIndex;
            ClockSeconds = clockSeconds;
            EffectiveSpeed = effectiveSpeed;
            ActiveSpeedLeaseCount = activeSpeedLeaseCount;
            MissingLookupCount = missingLookupCount;
            HasQueuedCancel = hasQueuedCancel;
        }
    }

    /// <summary>确定性回放/联机状态快照（纯值类型）。</summary>
    public readonly struct AnimPlaybackSnapshot
    {
        public AnimDirection8 Direction { get; }
        public AnimStableId BaseClipId { get; }
        public AnimStableId BaseActiveClipId { get; }
        public byte BasePhase { get; }
        public double BaseClockSeconds { get; }
        public bool HasAction { get; }
        public AnimStableId ActionClipId { get; }
        public AnimStableId ActionActiveClipId { get; }
        public byte ActionPhase { get; }
        public int ActionPriority { get; }
        public double ActionSpeed { get; }
        public double ActionClockSeconds { get; }
        public bool BaseJustEntered { get; }
        public bool ActionJustEntered { get; }

        public AnimPlaybackSnapshot(
            AnimDirection8 direction,
            AnimStableId baseClipId,
            AnimStableId baseActiveClipId,
            byte basePhase,
            double baseClockSeconds,
            bool hasAction,
            AnimStableId actionClipId,
            AnimStableId actionActiveClipId,
            byte actionPhase,
            int actionPriority,
            double actionSpeed,
            double actionClockSeconds,
            bool baseJustEntered = false,
            bool actionJustEntered = false)
        {
            Direction = direction;
            BaseClipId = baseClipId;
            BaseActiveClipId = baseActiveClipId;
            BasePhase = basePhase;
            BaseClockSeconds = baseClockSeconds;
            HasAction = hasAction;
            ActionClipId = actionClipId;
            ActionActiveClipId = actionActiveClipId;
            ActionPhase = actionPhase;
            ActionPriority = actionPriority;
            ActionSpeed = actionSpeed;
            ActionClockSeconds = actionClockSeconds;
            BaseJustEntered = baseJustEntered;
            ActionJustEntered = actionJustEntered;
        }
    }
}
