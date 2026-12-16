using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace ZeroEngine.Leaderboards.Trusted
{
    /// <summary>
    /// Pure-C# zero-dependency JSON codec for trusted leaderboard wire payloads, receipts,
    /// error responses, and durable journals. 100% field-compatible with historical POB
    /// Unity JsonUtility journals and wire contracts.
    /// </summary>
    public static class TrustedLeaderboardJson
    {
        public const int MaxJournalBytes = 4 * 1024 * 1024;
        private const int MaxDepth = 16;

        public static string SerializeStartWire(LeaderboardRunStart start)
        {
            // Historical durable starts MUST retain their exact field shape after updates;
            // adding optional fields (or roomFlowVersion) would alter a lost-ack retry hash.
            var sb = new StringBuilder(256);
            sb.Append('{');
            WriteStringProp(sb, "clientRunId", start?.clientRunId, first: true);
            WriteStringProp(sb, "board", start?.board);
            WriteStringProp(sb, "build", start?.build);
            WriteStringProp(sb, "rules", start?.rules);
            WriteStringProp(sb, "content", start?.content);
            WriteStringProp(sb, "seed", start?.seed);
            WriteStringProp(sb, "ticket", start?.ticket);
            if (start != null && start.catalogRoute.IsSet)
            {
                WriteIntProp(sb, "startedAt", start.startedAt);
                sb.Append(",\"catalogRoute\":");
                WriteDeferredRoute(sb, start.catalogRoute);
            }
            else if (start != null && start.startedAt > 0)
            {
                WriteIntProp(sb, "startedAt", start.startedAt);
            }
            sb.Append('}');
            return sb.ToString();
        }

        public static string SerializeProgressWire(LeaderboardRunEvent progress)
        {
            if (progress == null)
                throw new ArgumentNullException(nameof(progress));

            var sb = new StringBuilder(256);
            sb.Append('{');
            WriteIntProp(sb, "sequence", progress.sequence, first: true);
            WriteStringProp(sb, "nonce", progress.nonce);
            WriteStringProp(sb, "kind", progress.kind);
            WriteIntProp(sb, "roomIndex", progress.roomIndex);
            WriteStringProp(sb, "room", progress.room);
            WriteIntProp(sb, "battleMs", progress.battleMs);
            if (!string.IsNullOrEmpty(progress.roomKind))
            {
                WriteStringProp(sb, "roomKind", progress.roomKind);
                if (progress.evidence?.version == 1)
                {
                    sb.Append(",\"evidence\":");
                    WriteEvidence(sb, progress.evidence);
                }
            }
            else if (progress.evidence?.version == 1)
            {
                // Old receivers reject extra fields even when null; emit evidence only for v1.
                sb.Append(",\"evidence\":");
                WriteEvidence(sb, progress.evidence);
            }
            sb.Append('}');
            return sb.ToString();
        }

        public static string SerializeBatchWire(LeaderboardRunBatch batch)
        {
            if (batch == null)
                throw new ArgumentNullException(nameof(batch));

            var sb = new StringBuilder(512);
            WriteBatch(sb, batch);
            return sb.ToString();
        }

        public static string SerializeBatchEventWire(LeaderboardBatchEvent entry)
        {
            if (entry == null)
                throw new ArgumentNullException(nameof(entry));

            var sb = new StringBuilder(192);
            WriteBatchEvent(sb, entry);
            return sb.ToString();
        }

        public static string SerializeEventForEstimate(LeaderboardRunEvent item)
        {
            if (item == null)
                return "{}";
            return SerializeProgressWire(item);
        }

        public static string SerializeReceipt(LeaderboardRunReceipt receipt)
        {
            if (receipt == null)
                return "null";
            var sb = new StringBuilder(256);
            WriteReceipt(sb, receipt);
            return sb.ToString();
        }

        public static LeaderboardRunReceipt ParseReceipt(string json)
        {
            if (TryParseReceipt(json, out LeaderboardRunReceipt receipt))
                return receipt;
            return null;
        }

        public static bool TryParseReceipt(string json, out LeaderboardRunReceipt receipt)
        {
            receipt = null;
            if (string.IsNullOrWhiteSpace(json) || json.Length > TrustedLeaderboardRequestRejected.MaxErrorBodyChars)
                return false;

            var reader = new JsonReader(json, maxDepth: 8, maxTokens: 1024);
            if (!reader.TryReadRootObject(out var obj))
                return false;

            receipt = ReadReceipt(obj);
            return receipt != null;
        }

        public static bool TryExtractErrorCode(string json, out string errorCode)
        {
            errorCode = null;
            if (string.IsNullOrWhiteSpace(json) || json.Length > TrustedLeaderboardRequestRejected.MaxErrorBodyChars)
                return false;

            var reader = new JsonReader(json, maxDepth: 8, maxTokens: 1024);
            if (!reader.TryReadRootObject(out var obj))
                return false;

            if (obj.TryGetValue("error", out var val) && val.Kind == JsonKind.String)
            {
                errorCode = val.StringValue;
                return true;
            }
            return false;
        }

        public static string SerializeJournal(LeaderboardRunJournal journal)
        {
            if (journal == null)
                throw new ArgumentNullException(nameof(journal));

            var sb = new StringBuilder(1024);
            sb.Append('{');
            WriteStringProp(sb, "clientRunId", journal.clientRunId, first: true);
            WriteStringProp(sb, "board", journal.board);
            WriteStringProp(sb, "localBoard", journal.localBoard);
            WriteStringProp(sb, "slot", journal.slot);
            WriteStringProp(sb, "submitBoard", journal.submitBoard);
            WriteStringProp(sb, "catalogRevision", journal.catalogRevision);
            sb.Append(",\"deferredRoute\":");
            WriteDeferredRoute(sb, journal.deferredRoute);
            WriteStringProp(sb, "endpoint", journal.endpoint);
            WriteStringProp(sb, "targetBoard", journal.targetBoard);
            WriteBoolProp(sb, "startAttempted", journal.startAttempted);
            WriteBoolProp(sb, "startTicketRetried", journal.startTicketRetried);
            WriteStringProp(sb, "build", journal.build);
            WriteStringProp(sb, "startFailureCode", journal.startFailureCode);
            if (journal.pendingStart != null)
            {
                sb.Append(",\"pendingStart\":");
                WriteRunStart(sb, journal.pendingStart);
            }
            if (journal.preparedRoom != null)
            {
                sb.Append(",\"preparedRoom\":");
                WriteCheckpoint(sb, journal.preparedRoom);
            }
            WriteIntProp(sb, "reconcileEnterSequence", journal.reconcileEnterSequence);
            if (journal.receipt != null)
            {
                sb.Append(",\"receipt\":");
                WriteReceipt(sb, journal.receipt);
            }
            sb.Append(",\"pending\":[");
            if (journal.pending != null)
            {
                for (int i = 0; i < journal.pending.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    WriteRunEvent(sb, journal.pending[i]);
                }
            }
            sb.Append(']');
            if (journal.inflight != null)
            {
                sb.Append(",\"inflight\":");
                WriteRunEvent(sb, journal.inflight);
            }
            if (journal.inflightBatch != null)
            {
                sb.Append(",\"inflightBatch\":");
                WriteBatch(sb, journal.inflightBatch);
            }
            WriteIntProp(sb, "lastBattleMs", journal.lastBattleMs);
            WriteIntProp(sb, "lastClearedRoomIndex", journal.lastClearedRoomIndex);
            WriteStringProp(sb, "lastClearedRoom", journal.lastClearedRoom);
            WriteBoolProp(sb, "finishQueued", journal.finishQueued);
            WriteBoolProp(sb, "locallyRevoked", journal.locallyRevoked);
            WriteStringProp(sb, "error", journal.error);
            WriteIntProp(sb, "evidencePolicy", journal.evidencePolicy);
            sb.Append('}');
            return sb.ToString();
        }

        public static LeaderboardRunJournal DeserializeJournal(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return null;
            if (Encoding.UTF8.GetByteCount(json) > MaxJournalBytes)
                throw new InvalidDataException("Leaderboard journal exceeds the size limit.");

            var reader = new JsonReader(json, maxDepth: MaxDepth, maxTokens: 0);
            if (!reader.TryReadRootObject(out var obj))
                throw new ArgumentException("Invalid leaderboard journal JSON.");

            var journal = new LeaderboardRunJournal
            {
                clientRunId = GetString(obj, "clientRunId"),
                board = GetString(obj, "board"),
                localBoard = GetString(obj, "localBoard"),
                slot = GetString(obj, "slot"),
                submitBoard = GetString(obj, "submitBoard"),
                catalogRevision = GetString(obj, "catalogRevision"),
                deferredRoute = ReadDeferredRoute(GetObject(obj, "deferredRoute")),
                endpoint = GetString(obj, "endpoint"),
                targetBoard = GetString(obj, "targetBoard"),
                startAttempted = GetBool(obj, "startAttempted"),
                startTicketRetried = GetBool(obj, "startTicketRetried"),
                build = GetString(obj, "build"),
                startFailureCode = GetString(obj, "startFailureCode"),
                pendingStart = ReadRunStart(GetObject(obj, "pendingStart")),
                preparedRoom = ReadCheckpoint(GetObject(obj, "preparedRoom")),
                reconcileEnterSequence = GetInt(obj, "reconcileEnterSequence"),
                receipt = ReadReceipt(GetObject(obj, "receipt")),
                pending = ReadRunEventList(GetArray(obj, "pending")),
                inflight = ReadRunEvent(GetObject(obj, "inflight")),
                inflightBatch = ReadBatch(GetObject(obj, "inflightBatch")),
                lastBattleMs = GetInt(obj, "lastBattleMs"),
                lastClearedRoomIndex = GetInt(obj, "lastClearedRoomIndex"),
                lastClearedRoom = GetString(obj, "lastClearedRoom"),
                finishQueued = GetBool(obj, "finishQueued"),
                locallyRevoked = GetBool(obj, "locallyRevoked"),
                error = GetString(obj, "error"),
                evidencePolicy = GetInt(obj, "evidencePolicy")
            };

            // Normalize Unity JsonUtility empty-object placeholders cleanly.
            if (journal.pendingStart != null && string.IsNullOrEmpty(journal.pendingStart.clientRunId))
                journal.pendingStart = null;
            if (journal.preparedRoom != null &&
                string.IsNullOrEmpty(journal.preparedRoom.entryId) &&
                string.IsNullOrEmpty(journal.preparedRoom.clientRunId) &&
                journal.preparedRoom.roomIndex == 0 &&
                string.IsNullOrEmpty(journal.preparedRoom.room))
                journal.preparedRoom = null;
            if (journal.receipt != null &&
                string.IsNullOrEmpty(journal.receipt.runId) &&
                string.IsNullOrEmpty(journal.receipt.state) &&
                string.IsNullOrEmpty(journal.receipt.token))
                journal.receipt = null;
            if (journal.inflight != null && journal.inflight.sequence == 0 && string.IsNullOrEmpty(journal.inflight.kind))
                journal.inflight = null;
            if (journal.inflightBatch != null &&
                (journal.inflightBatch.events == null || journal.inflightBatch.sequence <= 0 || journal.inflightBatch.events.Count == 0))
                journal.inflightBatch = null;

            return journal;
        }

        public static LeaderboardRunJournal CloneJournal(LeaderboardRunJournal journal)
        {
            if (journal == null)
                return null;
            return DeserializeJournal(SerializeJournal(journal));
        }

        private static void WriteDeferredRoute(StringBuilder sb, DeferredLeaderboardRoute route)
        {
            sb.Append('{');
            WriteStringProp(sb, "channel", route.channel, first: true);
            WriteStringProp(sb, "slot", route.slot);
            WriteIntProp(sb, "season", route.season);
            WriteStringProp(sb, "logicalBoard", route.logicalBoard);
            WriteStringProp(sb, "targetBoard", route.targetBoard);
            sb.Append('}');
        }

        private static void WriteRunStart(StringBuilder sb, LeaderboardRunStart start)
        {
            sb.Append('{');
            WriteIntProp(sb, "roomFlowVersion", start.roomFlowVersion, first: true);
            WriteStringProp(sb, "clientRunId", start.clientRunId);
            WriteStringProp(sb, "board", start.board);
            WriteStringProp(sb, "build", start.build);
            WriteStringProp(sb, "rules", start.rules);
            WriteStringProp(sb, "content", start.content);
            WriteStringProp(sb, "seed", start.seed);
            WriteStringProp(sb, "ticket", start.ticket);
            WriteIntProp(sb, "startedAt", start.startedAt);
            sb.Append('}');
        }

        private static void WriteCheckpoint(StringBuilder sb, LeaderboardRoomCheckpoint checkpoint)
        {
            sb.Append('{');
            WriteStringProp(sb, "clientRunId", checkpoint.clientRunId, first: true);
            WriteStringProp(sb, "entryId", checkpoint.entryId);
            WriteIntProp(sb, "roomIndex", checkpoint.roomIndex);
            WriteStringProp(sb, "room", checkpoint.room);
            WriteIntProp(sb, "battleMs", checkpoint.battleMs);
            sb.Append('}');
        }

        private static void WriteReceipt(StringBuilder sb, LeaderboardRunReceipt receipt)
        {
            sb.Append('{');
            WriteStringProp(sb, "runId", receipt.runId, first: true);
            WriteStringProp(sb, "token", receipt.token);
            WriteIntProp(sb, "sequence", receipt.sequence);
            WriteStringProp(sb, "nonce", receipt.nonce);
            WriteStringProp(sb, "state", receipt.state);
            WriteIntProp(sb, "score", receipt.score);
            WriteStringProp(sb, "targetBoard", receipt.targetBoard);
            WriteDoubleProp(sb, "expiresAt", receipt.expiresAt);
            WriteIntProp(sb, "evidenceVersion", receipt.evidenceVersion);
            WriteIntProp(sb, "roomKinds", receipt.roomKinds);
            WriteIntProp(sb, "batchVersion", receipt.batchVersion);
            WriteIntProp(sb, "roomCursorVersion", receipt.roomCursorVersion);
            WriteIntProp(sb, "roomIndex", receipt.roomIndex);
            WriteStringProp(sb, "room", receipt.room);
            sb.Append('}');
        }

        private static void WriteRunEvent(StringBuilder sb, LeaderboardRunEvent ev)
        {
            if (ev == null)
            {
                sb.Append("null");
                return;
            }
            sb.Append('{');
            WriteIntProp(sb, "sequence", ev.sequence, first: true);
            WriteStringProp(sb, "nonce", ev.nonce);
            WriteStringProp(sb, "kind", ev.kind);
            WriteIntProp(sb, "roomIndex", ev.roomIndex);
            WriteStringProp(sb, "room", ev.room);
            WriteIntProp(sb, "battleMs", ev.battleMs);
            WriteStringProp(sb, "roomKind", ev.roomKind);
            if (ev.evidence?.version == 1)
            {
                sb.Append(",\"evidence\":");
                WriteEvidence(sb, ev.evidence);
            }
            sb.Append('}');
        }

        private static void WriteBatch(StringBuilder sb, LeaderboardRunBatch batch)
        {
            sb.Append('{');
            WriteIntProp(sb, "sequence", batch.sequence, first: true);
            WriteStringProp(sb, "nonce", batch.nonce);
            sb.Append(",\"events\":[");
            if (batch.events != null)
            {
                for (int i = 0; i < batch.events.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    WriteBatchEvent(sb, batch.events[i]);
                }
            }
            sb.Append("]}");
        }

        private static void WriteBatchEvent(StringBuilder sb, LeaderboardBatchEvent entry)
        {
            if (entry == null)
            {
                sb.Append("null");
                return;
            }
            sb.Append('{');
            WriteStringProp(sb, "kind", entry.kind, first: true);
            WriteIntProp(sb, "roomIndex", entry.roomIndex);
            WriteStringProp(sb, "room", entry.room);
            WriteIntProp(sb, "battleMs", entry.battleMs);
            if (!string.IsNullOrEmpty(entry.roomKind))
                WriteStringProp(sb, "roomKind", entry.roomKind);
            if (entry.evidence?.version == 1)
            {
                sb.Append(",\"evidence\":");
                WriteEvidence(sb, entry.evidence);
            }
            sb.Append('}');
        }

        private static void WriteEvidence(StringBuilder sb, LeaderboardRunEvidence evidence)
        {
            sb.Append('{');
            WriteIntProp(sb, "version", evidence.version, first: true);
            WriteBoolProp(sb, "complete", evidence.complete);
            sb.Append(",\"values\":[");
            if (evidence.values != null)
            {
                for (int i = 0; i < evidence.values.Length; i++)
                {
                    if (i > 0) sb.Append(',');
                    var item = evidence.values[i];
                    sb.Append('{');
                    WriteStringProp(sb, "name", item?.name, first: true);
                    WriteDoubleProp(sb, "value", item?.value ?? 0d);
                    sb.Append('}');
                }
            }
            sb.Append("]}");
        }

        private static void WriteStringProp(StringBuilder sb, string name, string value, bool first = false)
        {
            if (!first) sb.Append(',');
            sb.Append('"').Append(name).Append("\":");
            WriteJsonString(sb, value ?? string.Empty);
        }

        private static void WriteIntProp(StringBuilder sb, string name, int value, bool first = false)
        {
            if (!first) sb.Append(',');
            sb.Append('"').Append(name).Append("\":").Append(value.ToString(CultureInfo.InvariantCulture));
        }

        private static void WriteBoolProp(StringBuilder sb, string name, bool value, bool first = false)
        {
            if (!first) sb.Append(',');
            sb.Append('"').Append(name).Append("\":").Append(value ? "true" : "false");
        }

        private static void WriteDoubleProp(StringBuilder sb, string name, double value, bool first = false)
        {
            if (!first) sb.Append(',');
            if (double.IsNaN(value) || double.IsInfinity(value))
                value = 0d;
            sb.Append('"').Append(name).Append("\":").Append(value.ToString("G17", CultureInfo.InvariantCulture));
        }

        private static void WriteJsonString(StringBuilder sb, string value)
        {
            sb.Append('"');
            if (!string.IsNullOrEmpty(value))
            {
                for (int i = 0; i < value.Length; i++)
                {
                    char c = value[i];
                    switch (c)
                    {
                        case '"': sb.Append("\\\""); break;
                        case '\\': sb.Append("\\\\"); break;
                        case '\b': sb.Append("\\b"); break;
                        case '\f': sb.Append("\\f"); break;
                        case '\n': sb.Append("\\n"); break;
                        case '\r': sb.Append("\\r"); break;
                        case '\t': sb.Append("\\t"); break;
                        default:
                            if (c < 0x20)
                                sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                            else
                                sb.Append(c);
                            break;
                    }
                }
            }
            sb.Append('"');
        }

        private static DeferredLeaderboardRoute ReadDeferredRoute(Dictionary<string, JsonValue> obj)
        {
            if (obj == null)
                return default;
            return new DeferredLeaderboardRoute
            {
                channel = GetString(obj, "channel"),
                slot = GetString(obj, "slot"),
                season = GetInt(obj, "season"),
                logicalBoard = GetString(obj, "logicalBoard"),
                targetBoard = GetString(obj, "targetBoard")
            };
        }

        private static LeaderboardRunStart ReadRunStart(Dictionary<string, JsonValue> obj)
        {
            if (obj == null)
                return null;
            return new LeaderboardRunStart
            {
                roomFlowVersion = GetInt(obj, "roomFlowVersion"),
                clientRunId = GetString(obj, "clientRunId"),
                board = GetString(obj, "board"),
                build = GetString(obj, "build"),
                rules = GetString(obj, "rules"),
                content = GetString(obj, "content"),
                seed = GetString(obj, "seed"),
                ticket = GetString(obj, "ticket"),
                startedAt = GetInt(obj, "startedAt")
            };
        }

        private static LeaderboardRoomCheckpoint ReadCheckpoint(Dictionary<string, JsonValue> obj)
        {
            if (obj == null)
                return null;
            return new LeaderboardRoomCheckpoint
            {
                clientRunId = GetString(obj, "clientRunId"),
                entryId = GetString(obj, "entryId"),
                roomIndex = GetInt(obj, "roomIndex"),
                room = GetString(obj, "room"),
                battleMs = GetInt(obj, "battleMs")
            };
        }

        private static LeaderboardRunReceipt ReadReceipt(Dictionary<string, JsonValue> obj)
        {
            if (obj == null)
                return null;
            return new LeaderboardRunReceipt
            {
                runId = GetString(obj, "runId"),
                token = GetString(obj, "token"),
                sequence = GetInt(obj, "sequence"),
                nonce = GetString(obj, "nonce"),
                state = GetString(obj, "state"),
                score = GetInt(obj, "score"),
                targetBoard = GetString(obj, "targetBoard"),
                expiresAt = GetDouble(obj, "expiresAt"),
                evidenceVersion = GetInt(obj, "evidenceVersion"),
                roomKinds = GetInt(obj, "roomKinds"),
                batchVersion = GetInt(obj, "batchVersion"),
                roomCursorVersion = GetInt(obj, "roomCursorVersion"),
                roomIndex = GetInt(obj, "roomIndex"),
                room = GetString(obj, "room")
            };
        }

        private static List<LeaderboardRunEvent> ReadRunEventList(List<JsonValue> array)
        {
            var list = new List<LeaderboardRunEvent>();
            if (array == null)
                return list;
            for (int i = 0; i < array.Count; i++)
            {
                if (array[i].Kind == JsonKind.Object)
                {
                    var item = ReadRunEvent(array[i].ObjectValue);
                    if (item != null) list.Add(item);
                }
            }
            return list;
        }

        private static LeaderboardRunEvent ReadRunEvent(Dictionary<string, JsonValue> obj)
        {
            if (obj == null)
                return null;
            return new LeaderboardRunEvent
            {
                sequence = GetInt(obj, "sequence"),
                nonce = GetString(obj, "nonce"),
                kind = GetString(obj, "kind"),
                roomIndex = GetInt(obj, "roomIndex"),
                room = GetString(obj, "room"),
                battleMs = GetInt(obj, "battleMs"),
                roomKind = GetString(obj, "roomKind"),
                evidence = ReadEvidence(GetObject(obj, "evidence"))
            };
        }

        private static LeaderboardRunBatch ReadBatch(Dictionary<string, JsonValue> obj)
        {
            if (obj == null)
                return null;
            var batch = new LeaderboardRunBatch
            {
                sequence = GetInt(obj, "sequence"),
                nonce = GetString(obj, "nonce"),
                events = new List<LeaderboardBatchEvent>()
            };
            var arr = GetArray(obj, "events");
            if (arr != null)
            {
                for (int i = 0; i < arr.Count; i++)
                {
                    if (arr[i].Kind == JsonKind.Object)
                    {
                        var ev = ReadBatchEvent(arr[i].ObjectValue);
                        if (ev != null) batch.events.Add(ev);
                    }
                }
            }
            return batch;
        }

        private static LeaderboardBatchEvent ReadBatchEvent(Dictionary<string, JsonValue> obj)
        {
            if (obj == null)
                return null;
            return new LeaderboardBatchEvent
            {
                kind = GetString(obj, "kind"),
                roomIndex = GetInt(obj, "roomIndex"),
                room = GetString(obj, "room"),
                battleMs = GetInt(obj, "battleMs"),
                roomKind = GetString(obj, "roomKind"),
                evidence = ReadEvidence(GetObject(obj, "evidence"))
            };
        }

        private static LeaderboardRunEvidence ReadEvidence(Dictionary<string, JsonValue> obj)
        {
            if (obj == null)
                return null;
            int version = GetInt(obj, "version");
            if (version != 1)
                return null;
            var arr = GetArray(obj, "values");
            var values = new List<LeaderboardObservedValue>();
            if (arr != null)
            {
                for (int i = 0; i < arr.Count; i++)
                {
                    if (arr[i].Kind == JsonKind.Object)
                    {
                        var vObj = arr[i].ObjectValue;
                        values.Add(new LeaderboardObservedValue
                        {
                            name = GetString(vObj, "name"),
                            value = GetDouble(vObj, "value")
                        });
                    }
                }
            }
            return new LeaderboardRunEvidence
            {
                version = version,
                complete = GetBool(obj, "complete"),
                values = values.ToArray()
            };
        }

        private static string GetString(Dictionary<string, JsonValue> obj, string key)
        {
            if (obj != null && obj.TryGetValue(key, out var val) && val.Kind == JsonKind.String)
                return val.StringValue;
            return null;
        }

        private static int GetInt(Dictionary<string, JsonValue> obj, string key)
        {
            if (obj != null && obj.TryGetValue(key, out var val) && val.Kind == JsonKind.Number)
            {
                if (val.DoubleValue >= int.MinValue && val.DoubleValue <= int.MaxValue)
                    return (int)val.DoubleValue;
            }
            return 0;
        }

        private static double GetDouble(Dictionary<string, JsonValue> obj, string key)
        {
            if (obj != null && obj.TryGetValue(key, out var val) && val.Kind == JsonKind.Number)
                return val.DoubleValue;
            return 0d;
        }

        private static bool GetBool(Dictionary<string, JsonValue> obj, string key)
        {
            if (obj != null && obj.TryGetValue(key, out var val) && val.Kind == JsonKind.Bool)
                return val.BoolValue;
            return false;
        }

        private static Dictionary<string, JsonValue> GetObject(Dictionary<string, JsonValue> obj, string key)
        {
            if (obj != null && obj.TryGetValue(key, out var val) && val.Kind == JsonKind.Object)
                return val.ObjectValue;
            return null;
        }

        private static List<JsonValue> GetArray(Dictionary<string, JsonValue> obj, string key)
        {
            if (obj != null && obj.TryGetValue(key, out var val) && val.Kind == JsonKind.Array)
                return val.ArrayValue;
            return null;
        }

        private enum JsonKind { Null, Bool, Number, String, Array, Object }

        private readonly struct JsonValue
        {
            public readonly JsonKind Kind;
            public readonly bool BoolValue;
            public readonly double DoubleValue;
            public readonly string StringValue;
            public readonly List<JsonValue> ArrayValue;
            public readonly Dictionary<string, JsonValue> ObjectValue;

            private JsonValue(JsonKind kind, bool b = false, double d = 0d, string s = null,
                List<JsonValue> arr = null, Dictionary<string, JsonValue> obj = null)
            {
                Kind = kind;
                BoolValue = b;
                DoubleValue = d;
                StringValue = s;
                ArrayValue = arr;
                ObjectValue = obj;
            }

            public static JsonValue Null => new(JsonKind.Null);
            public static JsonValue Bool(bool v) => new(JsonKind.Bool, b: v);
            public static JsonValue Number(double v) => new(JsonKind.Number, d: v);
            public static JsonValue String(string v) => new(JsonKind.String, s: v);
            public static JsonValue Array(List<JsonValue> v) => new(JsonKind.Array, arr: v);
            public static JsonValue Object(Dictionary<string, JsonValue> v) => new(JsonKind.Object, obj: v);
        }

        private struct JsonReader
        {
            private readonly string text;
            private readonly int maxDepth;
            private readonly int maxTokens;
            private int pos;
            private int tokens;

            public JsonReader(string text, int maxDepth, int maxTokens)
            {
                this.text = text;
                this.maxDepth = maxDepth;
                this.maxTokens = maxTokens;
                pos = 0;
                tokens = 0;
            }

            public bool TryReadRootObject(out Dictionary<string, JsonValue> root)
            {
                root = null;
                SkipWhitespace();
                if (!TryReadValue(0, out var val) || val.Kind != JsonKind.Object)
                    return false;
                SkipWhitespace();
                if (pos != text.Length)
                    return false;
                root = val.ObjectValue;
                return true;
            }

            private bool TryReadValue(int depth, out JsonValue val)
            {
                val = default;
                if (maxTokens > 0 && ++tokens > maxTokens)
                    return false;
                if (depth > maxDepth)
                    return false;
                SkipWhitespace();
                if (pos >= text.Length)
                    return false;

                char c = text[pos];
                if (c == '{') return TryReadObject(depth + 1, out val);
                if (c == '[') return TryReadArray(depth + 1, out val);
                if (c == '"')
                {
                    if (!TryReadString(out string s)) return false;
                    val = JsonValue.String(s);
                    return true;
                }
                if (c == 't') return TryReadLiteral("true", JsonValue.Bool(true), out val);
                if (c == 'f') return TryReadLiteral("false", JsonValue.Bool(false), out val);
                if (c == 'n') return TryReadLiteral("null", JsonValue.Null, out val);
                if (c == '-' || (c >= '0' && c <= '9')) return TryReadNumber(out val);
                return false;
            }

            private bool TryReadObject(int depth, out JsonValue val)
            {
                val = default;
                pos++; // '{'
                var dict = new Dictionary<string, JsonValue>(StringComparer.Ordinal);
                SkipWhitespace();
                if (pos < text.Length && text[pos] == '}')
                {
                    pos++;
                    val = JsonValue.Object(dict);
                    return true;
                }
                while (true)
                {
                    SkipWhitespace();
                    if (pos >= text.Length || text[pos] != '"')
                        return false;
                    if (!TryReadString(out string key))
                        return false;
                    SkipWhitespace();
                    if (pos >= text.Length || text[pos] != ':')
                        return false;
                    pos++;
                    if (!TryReadValue(depth, out var item))
                        return false;
                    dict[key] = item;
                    SkipWhitespace();
                    if (pos >= text.Length)
                        return false;
                    char next = text[pos++];
                    if (next == '}')
                    {
                        val = JsonValue.Object(dict);
                        return true;
                    }
                    if (next != ',')
                        return false;
                }
            }

            private bool TryReadArray(int depth, out JsonValue val)
            {
                val = default;
                pos++; // '['
                var list = new List<JsonValue>();
                SkipWhitespace();
                if (pos < text.Length && text[pos] == ']')
                {
                    pos++;
                    val = JsonValue.Array(list);
                    return true;
                }
                while (true)
                {
                    if (!TryReadValue(depth, out var item))
                        return false;
                    list.Add(item);
                    SkipWhitespace();
                    if (pos >= text.Length)
                        return false;
                    char next = text[pos++];
                    if (next == ']')
                    {
                        val = JsonValue.Array(list);
                        return true;
                    }
                    if (next != ',')
                        return false;
                }
            }

            private bool TryReadString(out string result)
            {
                result = null;
                pos++; // '"'
                var sb = new StringBuilder();
                while (pos < text.Length)
                {
                    char c = text[pos++];
                    if (c == '"')
                    {
                        result = sb.ToString();
                        return true;
                    }
                    if (c < 0x20)
                        return false;
                    if (c == '\\')
                    {
                        if (pos >= text.Length)
                            return false;
                        char esc = text[pos++];
                        switch (esc)
                        {
                            case '"': sb.Append('"'); break;
                            case '\\': sb.Append('\\'); break;
                            case '/': sb.Append('/'); break;
                            case 'b': sb.Append('\b'); break;
                            case 'f': sb.Append('\f'); break;
                            case 'n': sb.Append('\n'); break;
                            case 'r': sb.Append('\r'); break;
                            case 't': sb.Append('\t'); break;
                            case 'u':
                                if (!TryReadHex4(out ushort codeUnit))
                                    return false;
                                sb.Append((char)codeUnit);
                                break;
                            default:
                                return false;
                        }
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
                return false;
            }

            private bool TryReadHex4(out ushort value)
            {
                value = 0;
                if (pos + 4 > text.Length) return false;
                int acc = 0;
                for (int i = 0; i < 4; i++)
                {
                    char h = text[pos++];
                    int d;
                    if (h >= '0' && h <= '9') d = h - '0';
                    else if (h >= 'a' && h <= 'f') d = 10 + (h - 'a');
                    else if (h >= 'A' && h <= 'F') d = 10 + (h - 'A');
                    else return false;
                    acc = (acc << 4) | d;
                }
                value = (ushort)acc;
                return true;
            }

            private bool TryReadLiteral(string literal, JsonValue result, out JsonValue val)
            {
                val = default;
                if (pos + literal.Length > text.Length ||
                    string.CompareOrdinal(text, pos, literal, 0, literal.Length) != 0)
                    return false;
                pos += literal.Length;
                val = result;
                return true;
            }

            private bool TryReadNumber(out JsonValue val)
            {
                val = default;
                int start = pos;
                if (text[pos] == '-') pos++;
                if (pos >= text.Length) return false;
                if (text[pos] == '0')
                {
                    pos++;
                }
                else if (text[pos] >= '1' && text[pos] <= '9')
                {
                    while (pos < text.Length && text[pos] >= '0' && text[pos] <= '9') pos++;
                }
                else
                {
                    return false;
                }

                if (pos < text.Length && text[pos] == '.')
                {
                    pos++;
                    if (pos >= text.Length || text[pos] < '0' || text[pos] > '9') return false;
                    while (pos < text.Length && text[pos] >= '0' && text[pos] <= '9') pos++;
                }

                if (pos < text.Length && (text[pos] == 'e' || text[pos] == 'E'))
                {
                    pos++;
                    if (pos < text.Length && (text[pos] == '+' || text[pos] == '-')) pos++;
                    if (pos >= text.Length || text[pos] < '0' || text[pos] > '9') return false;
                    while (pos < text.Length && text[pos] >= '0' && text[pos] <= '9') pos++;
                }

                string slice = text.Substring(start, pos - start);
                if (!double.TryParse(slice, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) ||
                    double.IsNaN(parsed) || double.IsInfinity(parsed))
                    return false;

                val = JsonValue.Number(parsed);
                return true;
            }

            private void SkipWhitespace()
            {
                while (pos < text.Length)
                {
                    char c = text[pos];
                    if (c == ' ' || c == '\t' || c == '\r' || c == '\n') pos++;
                    else break;
                }
            }
        }
    }
}
