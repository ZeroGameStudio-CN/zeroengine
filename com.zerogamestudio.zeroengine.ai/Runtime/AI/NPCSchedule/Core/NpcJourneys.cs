using System;
using System.Collections.Generic;

namespace ZeroEngine.AI.NPCSchedule
{
    /// <summary>沿有向路线的局部位置。坐标和里程的单位由路网决定，和场景实例无关。</summary>
    [Serializable]
    public struct NpcLocation
    {
        public string Region;
        public string Segment;
        public double Distance;

        public NpcLocation(string region, string segment, double distance)
        {
            Region = region;
            Segment = segment;
            Distance = distance;
            Validate();
        }

        internal void Validate()
        {
            if (string.IsNullOrWhiteSpace(Region) || string.IsNullOrWhiteSpace(Segment) ||
                double.IsNaN(Distance) || double.IsInfinity(Distance))
                throw new ArgumentException("Invalid NPC location.");
        }

        internal bool Matches(NpcLocation other) =>
            Region == other.Region && Segment == other.Segment && Distance.Equals(other.Distance);
    }

    /// <summary>显式经过时间与里程。相邻段在末端交接，移动中始终归前段。相同里程可表示停留。</summary>
    public sealed class NpcRoute
    {
        public readonly struct Stop
        {
            public readonly long At;
            public readonly NpcLocation Location;
            public Stop(long at, NpcLocation location)
            {
                At = at;
                Location = location;
            }
        }

        private readonly Stop[] _stops;
        public string Id { get; }
        public long Duration => _stops[_stops.Length - 1].At;
        public bool Repeats { get; }
        public NpcLocation Start => _stops[0].Location;

        public NpcRoute(string id, bool repeats, params Stop[] stops)
        {
            if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("Missing path id.", nameof(id));
            if (stops == null || stops.Length < 2 || stops[0].At != 0)
                throw new ArgumentException("A route starts at zero and needs two stops.", nameof(stops));
            _stops = (Stop[])stops.Clone();
            for (int i = 0; i < _stops.Length; ++i)
            {
                _stops[i].Location.Validate();
                if (i != 0 && _stops[i].At <= _stops[i - 1].At)
                    throw new ArgumentException("Stop times must be strictly increasing.", nameof(stops));
            }
            if (repeats && !Start.Matches(_stops[_stops.Length - 1].Location))
                throw new ArgumentException("A repeating path must return to its start.");
            Id = id;
            Repeats = repeats;
        }

        public NpcLocation Sample(long elapsed)
        {
            if (elapsed < 0) throw new ArgumentOutOfRangeException(nameof(elapsed));
            if (Repeats) elapsed %= Duration;
            if (elapsed >= Duration) return _stops[_stops.Length - 1].Location;
            int first = 0;
            int last = _stops.Length - 1;
            while (last - first > 1)
            {
                int mid = first + (last - first) / 2;
                if (_stops[mid].At <= elapsed) first = mid;
                else last = mid;
            }
            var a = _stops[first];
            var b = _stops[last];
            if (a.At == elapsed) return a.Location;
            var value = a.Location;
            double fraction = (double)(elapsed - a.At) / (b.At - a.At);
            value.Distance = (1 - fraction) * value.Distance + fraction * b.Location.Distance;
            return value;
        }
    }

    public enum NpcTravelMode { Stationary, Travelling, Paused, Following, Retired }

    /// <summary>纯数据存档。暂停时以 Elapsed 记进度，行进时以 StartedAt 和世界时刻求当前位置。</summary>
    [Serializable]
    public struct NpcTravelRecord
    {
        public string Id;
        public string Home;
        public NpcLocation Position;
        public NpcTravelMode Mode;
        public string Route;
        public long StartedAt;
        public long Elapsed;
        public string Party;
    }

    /// <summary>
    /// 每个会话一份。无人观察时推时钟是常数操作，查询才采样位置。角色外观与任务由各自系统维护。
    /// </summary>
    public sealed class NpcJourneys
    {
        private sealed class Entry
        {
            public NpcTravelRecord Record;
            public View Owner;
        }

        private sealed class View : IDisposable
        {
            private Entry _entry;
            public View(Entry entry) => _entry = entry;

            public void Dispose()
            {
                if (_entry != null && _entry.Owner == this) _entry.Owner = null;
                _entry = null;
            }
        }

        private readonly Dictionary<string, NpcRoute> _routes = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Entry> _people = new(StringComparer.Ordinal);
        public long Now { get; private set; }
        public int Count => _people.Count;

        public void Register(NpcRoute route)
        {
            if (route == null) throw new ArgumentNullException(nameof(route));
            if (!_routes.TryAdd(route.Id, route)) throw new InvalidOperationException("Duplicate route: " + route.Id);
        }

        public void AdvanceTo(long time)
        {
            if (time < Now) throw new ArgumentOutOfRangeException(nameof(time));
            Now = time;
        }

        /// <summary>地点重复出现时不覆盖人物住处、现址或已退场标记。</summary>
        public bool Seed(string id, NpcLocation origin)
        {
            if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("Missing NPC id.", nameof(id));
            origin.Validate();
            if (_people.ContainsKey(id)) return false;
            _people.Add(id, new Entry
            {
                Record = new NpcTravelRecord { Id = id, Home = origin.Region, Position = origin }
            });
            return true;
        }

        private Entry Resolve(string id)
        {
            if (!_people.TryGetValue(id, out var entry)) throw new KeyNotFoundException(id);
            ref var record = ref entry.Record;
            if (record.Mode == NpcTravelMode.Travelling)
            {
                var route = _routes[record.Route];
                record.Elapsed = Now - record.StartedAt;
                record.Position = route.Sample(record.Elapsed);
                if (!route.Repeats && record.Elapsed >= route.Duration)
                    Stop(ref record, NpcTravelMode.Stationary);
            }
            return entry;
        }

        private static void Stop(ref NpcTravelRecord record, NpcTravelMode mode)
        {
            record.Mode = mode;
            record.Route = null;
            record.Elapsed = 0;
            record.StartedAt = 0;
            record.Party = null;
        }

        public NpcTravelRecord Read(string id) => Resolve(id).Record;

        public bool Depart(string id, string routeId)
        {
            var entry = Resolve(id);
            ref var record = ref entry.Record;
            if (record.Mode != NpcTravelMode.Stationary || !_routes.TryGetValue(routeId, out var route)
                || !route.Start.Matches(record.Position)) return false;
            record.Route = route.Id;
            record.StartedAt = Now;
            record.Mode = NpcTravelMode.Travelling;
            return true;
        }

        public bool Pause(string id)
        {
            var entry = Resolve(id);
            if (entry.Record.Mode != NpcTravelMode.Travelling) return false;
            entry.Record.Mode = NpcTravelMode.Paused;
            return true;
        }

        public bool Resume(string id)
        {
            var entry = Resolve(id);
            if (entry.Record.Mode != NpcTravelMode.Paused) return false;
            entry.Record.StartedAt = Now - entry.Record.Elapsed;
            entry.Record.Mode = NpcTravelMode.Travelling;
            return true;
        }

        public bool Follow(string id, string party)
        {
            if (string.IsNullOrWhiteSpace(party)) throw new ArgumentException("Missing party id.", nameof(party));
            var entry = Resolve(id);
            if (entry.Record.Mode == NpcTravelMode.Retired || entry.Record.Mode == NpcTravelMode.Following) return false;
            Stop(ref entry.Record, NpcTravelMode.Following);
            entry.Record.Party = party;
            return true;
        }

        /// <summary>跟队期间位置由队伍给出，离队后从实际落脚点申请新行程，不能跳回旧路线。</summary>
        public bool PlaceWithParty(string id, string party, NpcLocation position, bool leave)
        {
            var entry = Resolve(id);
            if (entry.Record.Mode != NpcTravelMode.Following || entry.Record.Party != party) return false;
            position.Validate();
            entry.Record.Position = position;
            if (leave) Stop(ref entry.Record, NpcTravelMode.Stationary);
            return true;
        }

        public bool Retire(string id)
        {
            var entry = Resolve(id);
            if (entry.Record.Mode == NpcTravelMode.Retired || entry.Owner != null) return false;
            Stop(ref entry.Record, NpcTravelMode.Retired);
            return true;
        }

        // 移动到另一侧时允许携带原有实例。两侧不能同时借出重叠的人物。
        public bool TryClaimView(string id, string region, out IDisposable lease)
        {
            lease = null;
            if (!_people.ContainsKey(id)) return false;
            var entry = Resolve(id);
            if (entry.Owner != null || entry.Record.Mode == NpcTravelMode.Retired ||
                entry.Record.Position.Region != region) return false;
            lease = entry.Owner = new View(entry);
            return true;
        }

        public NpcTravelRecord[] Capture()
        {
            var ids = new string[_people.Count];
            _people.Keys.CopyTo(ids, 0);
            Array.Sort(ids, StringComparer.Ordinal);
            var result = new NpcTravelRecord[ids.Length];
            for (int i = 0; i < ids.Length; ++i) result[i] = Read(ids[i]);
            return result;
        }

        /// <summary>先恢复到新会话，所有记录与目录都校验通过才返回。旧持有者无法释放新实例。</summary>
        public static NpcJourneys Restore(long time, IEnumerable<NpcRoute> routes, IEnumerable<NpcTravelRecord> snapshot)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            var next = new NpcJourneys();
            next.AdvanceTo(time);
            if (routes != null) foreach (var route in routes) next.Register(route);
            foreach (var item in snapshot)
            {
                if (string.IsNullOrWhiteSpace(item.Id) || string.IsNullOrWhiteSpace(item.Home)
                    || item.Mode < NpcTravelMode.Stationary || item.Mode > NpcTravelMode.Retired
                    || item.StartedAt < 0 || item.StartedAt > time || item.Elapsed < 0 || item.Elapsed > time - item.StartedAt)
                    throw new ArgumentException("Invalid NPC snapshot.", nameof(snapshot));
                item.Position.Validate();
                if (item.Mode == NpcTravelMode.Travelling || item.Mode == NpcTravelMode.Paused)
                {
                    if (string.IsNullOrWhiteSpace(item.Route) || !next._routes.TryGetValue(item.Route, out var path)
                        || item.Mode == NpcTravelMode.Travelling && item.Elapsed != time - item.StartedAt
                        || !path.Repeats && item.Elapsed >= path.Duration || !item.Position.Matches(path.Sample(item.Elapsed)))
                        throw new ArgumentException("Inconsistent NPC route: " + item.Id, nameof(snapshot));
                }
                else if (!string.IsNullOrEmpty(item.Route) || item.Elapsed != 0 || item.StartedAt != 0)
                    throw new ArgumentException("Unexpected NPC route: " + item.Id, nameof(snapshot));
                if ((item.Mode == NpcTravelMode.Following) != !string.IsNullOrWhiteSpace(item.Party)
                    || !next._people.TryAdd(item.Id, new Entry { Record = item }))
                    throw new ArgumentException("Duplicate NPC or invalid party: " + item.Id, nameof(snapshot));
            }
            return next;
        }
    }
}
