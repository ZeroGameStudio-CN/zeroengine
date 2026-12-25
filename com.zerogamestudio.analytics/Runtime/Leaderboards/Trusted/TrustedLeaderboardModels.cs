using System;
using System.Collections.Generic;

namespace ZeroEngine.Leaderboards.Trusted
{
    /// <summary>
    /// Deferred catalog route metadata frozen at run start so restarts and lost-ack retries
    /// never drift onto a different board or season.
    /// </summary>
    [Serializable]
    public struct DeferredLeaderboardRoute
    {
        public string channel;
        public string slot;
        public int season;
        public string logicalBoard;
        public string targetBoard;

        public bool IsSet => !string.IsNullOrEmpty(channel);
    }

    [Serializable]
    public sealed class LeaderboardObservedValue
    {
        public string name;
        public double value;
    }

    [Serializable]
    public sealed class LeaderboardRunEvidence
    {
        public const int MaxValues = 64;

        // Zero distinguishes empty legacy objects from real v1 evidence.
        public int version;
        public bool complete;
        public LeaderboardObservedValue[] values = Array.Empty<LeaderboardObservedValue>();

        [NonSerialized]
        internal bool frozen;

        public static LeaderboardRunEvidence Freeze(LeaderboardRunEvidence source)
        {
            if (source == null || source.version != 1)
                return null;
            if (source.frozen)
                return source;

            var result = new LeaderboardRunEvidence
            {
                version = 1,
                complete = source.complete,
                frozen = true
            };
            var captured = new List<LeaderboardObservedValue>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            if (source.values == null)
            {
                result.complete = false;
            }
            else
            {
                foreach (var item in source.values)
                {
                    bool valid = item != null
                        && !string.IsNullOrEmpty(item.name)
                        && item.name.Length <= 80
                        && !double.IsNaN(item.value)
                        && !double.IsInfinity(item.value);
                    if (valid)
                    {
                        foreach (char c in item.name)
                        {
                            if (c < 32 || c > 127)
                            {
                                valid = false;
                                break;
                            }
                        }
                    }

                    if (!valid || captured.Count >= MaxValues || !names.Add(item.name))
                    {
                        result.complete = false;
                        continue;
                    }

                    captured.Add(new LeaderboardObservedValue { name = item.name, value = item.value });
                }
            }

            result.values = captured.ToArray();
            return result;
        }
    }

    [Serializable]
    public sealed class LeaderboardRunStart
    {
        public const int NativeRoomFlowVersion = 2;

        public int roomFlowVersion;
        public string clientRunId;
        public string board;
        public string build;
        public string rules;
        public string content;
        public string seed;
        public string ticket;
        public int startedAt;

        [NonSerialized]
        public DeferredLeaderboardRoute catalogRoute;
    }

    [Serializable]
    public sealed class LeaderboardRunReceipt
    {
        public string runId;
        public string token;
        public int sequence;
        public string nonce;
        public string state;
        public int score;
        public string targetBoard;
        public double expiresAt;
        public int evidenceVersion;
        public int roomKinds;
        public int batchVersion;
        public int roomCursorVersion;
        public int roomIndex;
        public string room;
    }

    [Serializable]
    public sealed class LeaderboardRunEvent
    {
        public int sequence;
        public string nonce;
        public string kind;
        public int roomIndex;
        public string room;
        public int battleMs;
        public string roomKind;
        public LeaderboardRunEvidence evidence;
    }

    [Serializable]
    public sealed class LeaderboardBatchEvent
    {
        public string kind;
        public int roomIndex;
        public string room;
        public int battleMs;
        public string roomKind;
        public LeaderboardRunEvidence evidence;
    }

    [Serializable]
    public sealed class LeaderboardRunBatch
    {
        public const int MaxEvents = 16;
        public const int MaxBytes = 16 * 1024;

        public int sequence;
        public string nonce;
        public List<LeaderboardBatchEvent> events = new();
    }

    [Serializable]
    public sealed class LeaderboardRoomCheckpoint
    {
        public string clientRunId;
        public string entryId;
        public int roomIndex;
        public string room;
        public int battleMs;
    }

    /// <summary>
    /// Durable per-run trusted leaderboard outbox journal.
    /// Field names are frozen for 100% compatibility with historical POB journals on disk.
    /// </summary>
    [Serializable]
    public sealed class LeaderboardRunJournal
    {
        public string clientRunId;
        public string board;
        public string localBoard;
        public string slot;
        public string submitBoard;
        public string catalogRevision;
        public DeferredLeaderboardRoute deferredRoute;
        public string endpoint;
        public string targetBoard;
        public bool startAttempted;
        public bool startTicketRetried;
        public string build;
        public string startFailureCode;
        public LeaderboardRunStart pendingStart;
        public LeaderboardRoomCheckpoint preparedRoom;
        public int reconcileEnterSequence;
        public LeaderboardRunReceipt receipt;
        public List<LeaderboardRunEvent> pending = new();
        public LeaderboardRunEvent inflight;
        public LeaderboardRunBatch inflightBatch;
        public int lastBattleMs;
        public int lastClearedRoomIndex;
        public string lastClearedRoom;
        public bool finishQueued;
        public bool locallyRevoked;
        public string error;
        // Frozen per-run evidence sampling policy: 0=legacy/unresolved, -1=disabled, 1=all_progress, 2=clear_only.
        public int evidencePolicy;

        public bool MatchesBoard(string candidate) =>
            !string.IsNullOrEmpty(candidate) &&
            (string.Equals(board, candidate, StringComparison.Ordinal) ||
             (!string.IsNullOrEmpty(localBoard) && string.Equals(localBoard, candidate, StringComparison.Ordinal)));
    }
}
