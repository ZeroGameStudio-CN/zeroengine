using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace ZeroEngine.Rooms
{
    public sealed class RoomTagSet
    {
        private readonly HashSet<RoomTagId> membership;
        public IReadOnlyList<RoomTagId> Ids { get; }

        public RoomTagSet(IEnumerable<RoomTagId> tags)
        {
            RoomTagId[] values = (tags ?? throw new ArgumentNullException(nameof(tags)))
                .Distinct().OrderBy(value => value).ToArray();
            if (values.Any(value => !value.IsValid))
                throw new ArgumentException("A room cannot contain an unresolved tag.", nameof(tags));
            membership = new HashSet<RoomTagId>(values);
            Ids = Array.AsReadOnly(values);
        }

        public bool Contains(RoomTagId id) => membership.Contains(id);
    }

    public sealed class RoomTagQuery
    {
        public static RoomTagQuery Unrestricted { get; } = new RoomTagQuery();
        public IReadOnlyList<RoomTagId> All { get; }
        public IReadOnlyList<RoomTagId> Any { get; }
        public IReadOnlyList<RoomTagId> None { get; }

        public RoomTagQuery(IEnumerable<RoomTagId> all = null,
            IEnumerable<RoomTagId> any = null, IEnumerable<RoomTagId> none = null)
        {
            All = Normalize(all);
            Any = Normalize(any);
            None = Normalize(none);
            if (All.Intersect(None).Any())
                throw new ArgumentException("A required tag cannot also be excluded.");
            if (Any.Count > 0 && Any.All(value => None.Contains(value)))
                throw new ArgumentException("Every alternative tag is excluded.");
        }

        public bool Matches(RoomTagSet tags)
        {
            if (tags == null) throw new ArgumentNullException(nameof(tags));
            for (int i = 0; i < All.Count; i++)
                if (!tags.Contains(All[i])) return false;
            for (int i = 0; i < None.Count; i++)
                if (tags.Contains(None[i])) return false;
            if (Any.Count == 0) return true;
            for (int i = 0; i < Any.Count; i++)
                if (tags.Contains(Any[i])) return true;
            return false;
        }

        private static ReadOnlyCollection<RoomTagId> Normalize(IEnumerable<RoomTagId> source)
        {
            RoomTagId[] values = (source ?? Array.Empty<RoomTagId>())
                .Distinct().OrderBy(value => value).ToArray();
            if (values.Any(value => !value.IsValid))
                throw new ArgumentException("An unresolved tag is not an unrestricted query.");
            return Array.AsReadOnly(values);
        }
    }

    public enum RoomPhase
    {
        None = 0,
        Entering = 1,
        Combat = 2,
        Trading = 3,
        Completed = 4,
        Exiting = 5
    }

    public enum ActiveRunRequirement
    {
        Any = 0,
        ActiveRun = 1,
        NoActiveRun = 2
    }

    public sealed class RoomContext
    {
        public RoomId RoomId { get; }
        public RoomTagSet Tags { get; }
        public GameModeId? ModeId { get; }
        public StageId? StageId { get; }
        public string RunId { get; }
        public RoomPhase Phase { get; }
        public int ProgressStep { get; }
        public long RoomEpoch { get; }
        public bool HasActiveMode => ModeId.HasValue;
        public bool HasActiveRun => !string.IsNullOrEmpty(RunId);
        public string GameplayContextKey { get; }

        public RoomContext(RoomId roomId, RoomTagSet tags, RoomPhase phase,
            long roomEpoch, string runId = null, GameModeId? modeId = null,
            StageId? stageId = null, int progressStep = 0, string gameplayContextKey = "")
        {
            if (!roomId.IsValid) throw new ArgumentException("Room identity is required.", nameof(roomId));
            if (!Enum.IsDefined(typeof(RoomPhase), phase)) throw new ArgumentOutOfRangeException(nameof(phase));
            if (roomEpoch < 0) throw new ArgumentOutOfRangeException(nameof(roomEpoch));
            if (progressStep < 0) throw new ArgumentOutOfRangeException(nameof(progressStep));
            bool hasRun = !string.IsNullOrEmpty(runId);
            if (hasRun && (!modeId.HasValue || string.IsNullOrWhiteSpace(runId)) ||
                modeId.HasValue && !modeId.Value.IsValid || stageId.HasValue && !stageId.Value.IsValid)
                throw new ArgumentException("A run requires its mode; mode and stage identities must be resolved.");
            if (!modeId.HasValue && stageId.HasValue || !hasRun && progressStep != 0)
                throw new ArgumentException("A global hub has no mode stage, and a no-run context has no run-plan coordinate.");
            if (gameplayContextKey == null || gameplayContextKey.Length > 0 && string.IsNullOrWhiteSpace(gameplayContextKey))
                throw new ArgumentException("An explicit gameplay context key cannot be whitespace.");
            GameplayContextKey = gameplayContextKey;
            RoomId = roomId;
            Tags = tags ?? throw new ArgumentNullException(nameof(tags));
            Phase = phase;
            RoomEpoch = roomEpoch;
            RunId = runId ?? string.Empty;
            ModeId = modeId;
            StageId = stageId;
            ProgressStep = progressStep;
        }
    }

    public sealed class RoomContextClause
    {
        public RoomTagQuery Tags { get; }
        public IReadOnlyList<RoomId> Rooms { get; }
        public IReadOnlyList<GameModeId> Modes { get; }
        public IReadOnlyList<StageId> Stages { get; }
        public IReadOnlyList<RoomPhase> Phases { get; }
        public ActiveRunRequirement ActiveRun { get; }
        public int? MinProgressStep { get; }
        public int? MaxProgressStep { get; }
        public IReadOnlyList<string> GameplayContexts { get; }

        public RoomContextClause(RoomTagQuery tags = null, IEnumerable<RoomId> rooms = null,
            IEnumerable<GameModeId> modes = null, IEnumerable<StageId> stages = null,
            IEnumerable<RoomPhase> phases = null, ActiveRunRequirement activeRun = ActiveRunRequirement.Any,
            int? minProgressStep = null, int? maxProgressStep = null, IEnumerable<string> gameplayContexts = null)
        {
            Tags = tags ?? RoomTagQuery.Unrestricted;
            Rooms = Array.AsReadOnly((rooms ?? Array.Empty<RoomId>()).Distinct().OrderBy(id => id).ToArray());
            Modes = Array.AsReadOnly((modes ?? Array.Empty<GameModeId>()).Distinct().OrderBy(id => id).ToArray());
            Stages = Array.AsReadOnly((stages ?? Array.Empty<StageId>()).Distinct().OrderBy(id => id).ToArray());
            Phases = Array.AsReadOnly((phases ?? Array.Empty<RoomPhase>()).Distinct().OrderBy(value => value).ToArray());
            if (Rooms.Any(id => !id.IsValid) || Modes.Any(id => !id.IsValid) || Stages.Any(id => !id.IsValid))
                throw new ArgumentException("Unresolved context identities are invalid.");
            if (Phases.Any(value => !Enum.IsDefined(typeof(RoomPhase), value)) ||
                !Enum.IsDefined(typeof(ActiveRunRequirement), activeRun))
                throw new ArgumentException("Unknown phase or run requirement.");
            if (minProgressStep < 0 || maxProgressStep < 0 || minProgressStep > maxProgressStep)
                throw new ArgumentException("Progress bounds must be nonnegative and ordered.");
            if (activeRun == ActiveRunRequirement.NoActiveRun &&
                (minProgressStep.HasValue || maxProgressStep.HasValue))
                throw new ArgumentException("A no-run selector cannot require run-plan progress.");
            GameplayContexts = Array.AsReadOnly((gameplayContexts ?? Array.Empty<string>()).Distinct(StringComparer.Ordinal)
                .OrderBy(value => value, StringComparer.Ordinal).ToArray());
            if (GameplayContexts.Any(string.IsNullOrWhiteSpace)) throw new ArgumentException("A gameplay context selector contains an unresolved key.");
            ActiveRun = activeRun;
            MinProgressStep = minProgressStep;
            MaxProgressStep = maxProgressStep;
        }

        public bool Matches(RoomContext context)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (ActiveRun == ActiveRunRequirement.ActiveRun && !context.HasActiveRun ||
                ActiveRun == ActiveRunRequirement.NoActiveRun && context.HasActiveRun) return false;
            if (GameplayContexts.Count > 0 && !GameplayContexts.Contains(context.GameplayContextKey)) return false;
            if (!Tags.Matches(context.Tags) || Rooms.Count > 0 && !Rooms.Contains(context.RoomId)) return false;
            if (Modes.Count > 0 && (!context.ModeId.HasValue || !Modes.Contains(context.ModeId.Value))) return false;
            if (Stages.Count > 0 && (!context.StageId.HasValue || !Stages.Contains(context.StageId.Value))) return false;
            if (Phases.Count > 0 && !Phases.Contains(context.Phase)) return false;
            if (MinProgressStep.HasValue || MaxProgressStep.HasValue)
            {
                if (!context.HasActiveRun) return false;
                if (MinProgressStep.HasValue && context.ProgressStep < MinProgressStep.Value) return false;
                if (MaxProgressStep.HasValue && context.ProgressStep > MaxProgressStep.Value) return false;
            }
            return true;
        }
    }

    public sealed class RoomContextQuery
    {
        public static RoomContextQuery Unrestricted { get; } =
            new RoomContextQuery(new[] { new RoomContextClause() });
        public IReadOnlyList<RoomContextClause> Alternatives { get; }

        public RoomContextQuery(IEnumerable<RoomContextClause> alternatives)
        {
            RoomContextClause[] values = (alternatives ?? throw new ArgumentNullException(nameof(alternatives))).ToArray();
            if (values.Length == 0 || values.Any(value => value == null))
                throw new ArgumentException("A query requires at least one explicit clause.", nameof(alternatives));
            Alternatives = Array.AsReadOnly(values);
        }

        public bool Matches(RoomContext context)
        {
            foreach (RoomContextClause clause in Alternatives)
                if (clause.Matches(context)) return true;
            return false;
        }
    }
}
