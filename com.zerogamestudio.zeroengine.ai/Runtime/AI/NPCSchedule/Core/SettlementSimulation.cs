using System;
using System.Collections.Generic;
using ZeroEngine.AI.Life;

namespace ZeroEngine.AI.NPCSchedule
{
    /// <summary>
    /// 小城共享的行人调度器。只认识步行网络、兴趣掩码与目的地，不使用引擎时钟、随机单例或场景对象。
    /// 每个地点允许一名行人停留，途经不占用。仿真和呈现分别以固定步长和插值推进。
    /// </summary>
    public sealed partial class SettlementSimulation
    {
        public enum State { Home, Walking, Visiting, Chatting, Waiting, Yielding }
        public readonly struct Point
        {
            public readonly float X, Y;
            public Point(float x, float y) { X = x; Y = y; }
            internal float LengthSquared => X * X + Y * Y;
            internal float Length => (float)Math.Sqrt(LengthSquared);
            internal bool Valid => Finite(X) && Finite(Y);
            internal Point Unit => this * (1f / Math.Max(.00001f, Length));
            public static Point operator +(Point a, Point b) => new Point(a.X + b.X, a.Y + b.Y);
            public static Point operator -(Point a, Point b) => new Point(a.X - b.X, a.Y - b.Y);
            public static Point operator *(Point p, float scale) => new Point(p.X * scale, p.Y * scale);
            internal static float Dot(Point a, Point b) => a.X * b.X + a.Y * b.Y;
        }

        public readonly struct Site
        {
            public readonly Point Position, Look;
            public readonly int Activity;
            public readonly float Stay, Shelter;
            /// <param name="activity">0 表示只通行，非零位表示可参与的活动。</param>
            /// <param name="stay">到达后停留的基准秒数。</param>
            /// <param name="shelter">0 至 1。越大表示风雨时越受欢迎。</param>
            public Site(Point position, Point look, int activity, float stay = 2f, float shelter = 0)
            {
                if (!position.Valid || !look.Valid || activity < 0 || !Finite(stay) || stay <= 0
                    || !Finite(shelter) || shelter < 0 || shelter > 1) throw new ArgumentOutOfRangeException(nameof(position));
                Position = position;
                Look = look;
                Activity = activity;
                Stay = stay;
                Shelter = shelter;
            }
        }

        public readonly struct Path
        {
            public readonly int A, B;
            public Path(int a, int b) { A = a; B = b; }
        }

        public readonly struct Pose
        {
            public readonly Point Position, Facing;
            public readonly float Speed, Distance;
            public readonly State Motion;
            public readonly int Destination, Partner, Visits;
            public readonly bool Attentive;

            internal Pose(Point position, Point facing, float speed, float distance, State motion,
                int destination, int partner, int visits, bool attentive)
            {
                Position = position;
                Facing = facing;
                Speed = speed;
                Distance = distance;
                Motion = motion;
                Destination = destination;
                Partner = partner;
                Visits = visits;
                Attentive = attentive;
            }
        }

        private sealed class Walker
        {
            public Point At, Prev, Velocity, Next, Facing, BaseLook;
            public float Pace, Radius, Distance, Timer, ChatDelay, Attention, Glance, Blocked, Best, Rethink, Range;
            public bool Searching, Engaged, OffStreet;
            public int ShelterGroup, WeatherSpeed=100;
            public bool PersonalWeather, SeekingRoof, Shielded;
            public Witness Observer;
            public float PassingSide, HoldSide;
            public int Surface;
            public int Interests, Node, Home, Aim = -1, Hop, Former = -1, Partner = -1, Visits;
            public State Motion;
            public uint Seed;
            public bool IsMobile => Pace > 0;

            public float Sample()
            {
                uint v = Seed;
                v ^= v << 13;
                v ^= v >> 17;
                v ^= v << 5;
                Seed = v;
                return (v & 0xffffff) / 16777216f;
            }
        }

        private readonly Site[] _sites;
        private readonly int[,] _hop;
        private readonly float[,] _cost;
        private readonly int[] _owners;
        private readonly Func<float, float, bool> _allowed;
        private readonly List<Walker> _walkers = new List<Walker>();
        private readonly uint _seed;
        private double _timeDebt;
        private long _tick;
        private const float Step = .05f;
        private const float Infinity = float.PositiveInfinity;
        public int Count => _walkers.Count;
        public int SiteCount => _sites.Length;
        public int Arrivals { get; private set; }
        public int Conversations { get; private set; }
        public int Detours { get; private set; }
        public int WeatherVisits { get; private set; }
        public int Stalls { get; private set; }
        public int AssistedTurns { get; private set; }
        public int Greetings { get; private set; }
        public int Decisions { get; private set; }
        public int Appointments { get; private set; }
        public bool IsEngaged(int id) => _walkers[id].Engaged;
        public long Ticks => _tick;
        public float Interpolation => (float)(_timeDebt / Step);

        /// <summary>一个实例对应一个小型步行网络。较大的城镇按街区拆开，避免建立无界全点对表。</summary>
        public SettlementSimulation(IReadOnlyList<Site> sites, IReadOnlyList<Path> edges,
            uint seed, Func<float, float, bool> allowed = null)
        {
            if (sites == null || edges == null) throw new ArgumentNullException(sites == null ? nameof(sites) : nameof(edges));
            int n = sites.Count;
            if (n < 1 || n > 384) throw new ArgumentOutOfRangeException(nameof(sites));
            _sites = new Site[n];
            _owners = new int[n];
            _cost = new float[n, n];
            _hop = new int[n, n];
            _allowed = allowed;
            _seed = seed;
            for (int a = 0; a < n; a++)
            {
                Site site = sites[a];
                if (site.Stay <= 0 || !Valid(site.Position)) throw new ArgumentException("Invalid site " + a, nameof(sites));
                _sites[a] = site;
                _owners[a] = -1;
                for (int b = 0; b < n; b++)
                {
                    _cost[a, b] = a == b ? 0 : Infinity;
                    _hop[a, b] = a == b ? a : -1;
                }
            }
            for (int i = 0; i < edges.Count; i++)
            {
                int a = edges[i].A, b = edges[i].B;
                if ((uint)a >= n || (uint)b >= n || a == b) throw new ArgumentOutOfRangeException(nameof(edges));
                var distance = (_sites[a].Position - _sites[b].Position).Length;
                if (distance < .01f || !Finite(distance)) throw new ArgumentException("Degenerate path", nameof(edges));
                _cost[a, b] = _cost[b, a] = distance;
                _hop[a, b] = b;
                _hop[b, a] = a;
            }
            for (int k = 0; k < n; k++)
            for (int a = 0; a < n; a++)
            {
                if (_hop[a, k] < 0) continue;
                for (int b = 0; b < n; b++)
                {
                    float cost = _cost[a, k] + _cost[k, b];
                    if (cost >= _cost[a, b]) continue;
                    _cost[a, b] = cost;
                    _hop[a, b] = _hop[a, k];
                }
            }
        }

        private static bool Finite(float x) => !float.IsNaN(x) && !float.IsInfinity(x);
        private bool Valid(Point p) => p.Valid && (_allowed == null || _allowed(p.X, p.Y));
        public int Owner(int site) => _owners[site];
        public bool Connected(int a, int b) => _hop[a, b] >= 0;

        public int Nearest(Point p)
        {
            if (!p.Valid) throw new ArgumentOutOfRangeException(nameof(p));
            float best = Infinity;
            int site = 0;
            for (int j = 0; j < _sites.Length; j++)
            {
                float d = (_sites[j].Position - p).LengthSquared;
                if (d >= best) continue;
                site = j;
                best = d;
            }
            return site;
        }

        /// <param name="pace">零为固定摊位或站岗，不参加道路寻路，仍能转身和招呼。</param>
        /// <param name="range">以出生附近的路网节点为中心，最大通行距离。</param>
        public int Add(Point spawn, Point look, float pace, float radius, int interests, float range)
        {
            if (!spawn.Valid || !look.Valid || !Finite(pace) || pace < 0 || !Finite(radius) || radius <= 0
                || !Finite(range) || range <= 0 || interests < 0 || (pace > 0 && !Valid(spawn)))
                throw new ArgumentOutOfRangeException(nameof(spawn));
            int id = Count;
            var home = Nearest(spawn);
            uint seed = unchecked(_seed ^ ((uint)id + 1) * 0x9e3779b9u);
            var w = new Walker
            {
                At = spawn, Prev = spawn, Next = spawn, Pace = pace, Node = home, Hop = home, Home = home,
                Radius = radius, Interests = interests, Range = range, Seed = seed == 0 ? 17u : seed,
                BaseLook = look.LengthSquared > .001f ? look.Unit : new Point(0, -1)
            };
            w.Facing = w.BaseLook;
            w.Timer = .1f + w.Sample() * (w.IsMobile ? 1.03f : 4.3f);
            w.ChatDelay = w.Sample() * 2.96f;
            w.Glance = w.Sample() * 1.6f;
            w.Motion = w.IsMobile ? State.Waiting : State.Home;
            _walkers.Add(w);
            return id;
        }

        public Pose Sample(int id)
        {
            var w = _walkers[id];
            return new Pose(w.Prev + (w.At - w.Prev) * Interpolation, w.Facing, w.Velocity.Length,
                w.Distance, w.Motion, w.Aim, w.Partner, w.Visits, w.Engaged || w.Attention > 0);
        }

        /// <summary>Legacy one-point input, retained for existing consumers.</summary>
        public void Tick(float delta, Point player, int open, float weather, bool social)
            => Advance(delta, player, null, open, weather, social, null);

        public void SetSurface(int id, int surface) => _walkers[id].Surface = surface;

        /// <summary>Receive confirmed local conditions at a semantic boundary. The cover group is a
        /// measured shared roof, not the destination the walker has merely decided to visit.</summary>
        public void SetPersonalWeather(int id,in WeatherDecision decision,int occupiedRoof,bool protectedFromRain)
        {
            if(occupiedRoof<0 || decision.MovementPercent<1 || decision.MovementPercent>100)
                throw new ArgumentException("Invalid local conditions.");
            var w=_walkers[id];
            w.PersonalWeather=true;
            w.ShelterGroup=occupiedRoof;
            w.WeatherSpeed=decision.MovementPercent;
            w.SeekingRoof=decision.Action==WeatherAction.SeekCover || decision.Action==WeatherAction.SeekShade;
            w.Shielded=protectedFromRain;
        }

        public bool TrySeekCover(int id,int open)
        {
            if(open<0)throw new ArgumentOutOfRangeException(nameof(open));
            var w=_walkers[id];
            if(w.OffStreet || !w.SeekingRoof || !w.IsMobile || w.Engaged || InResponse(w) || w.ShelterGroup!=0 ||
               w.Partner>=0)return false;
            if(w.Aim>=0 && _sites[w.Aim].Shelter>=.65f && (open&_sites[w.Aim].Activity)!=0 &&
                _owners[w.Aim]==id)return true;
            int selected=-1;
            float best=Infinity;
            for(int i=0;i<_sites.Length;i++)
            {
                var s=_sites[i];
                if(s.Shelter<.65f || (open&s.Activity)==0 || _owners[i]>=0 ||
                    _hop[w.Node,i]<0 || _cost[w.Home,i]>w.Range)continue;
                float loss=_cost[w.Node,i]+(1-s.Shelter)*6;
                if(loss>=best || Stationed(s.Position,w.Radius))continue;
                selected=i;best=loss;
            }
            return selected>=0 && TryAssignVisit(id,selected,open);
        }

        private static bool UnderSameRoof(Walker a,Walker b)=>
            a.ShelterGroup>0 && a.ShelterGroup==b.ShelterGroup && a.Surface==b.Surface;


        /// <summary>Independent current body observations, never a blended party position.
        /// The speaker is only used for attention. An empty list represents a quiet street.
        /// The optional predicate checks occlusion between walker id and body index.</summary>
        public void TickWithActors(float delta, Point speaker, IReadOnlyList<StreetBody> actors,
            int open, float weather, bool social, Func<int, int, bool> canObserve = null)
        {
            if (actors == null) throw new ArgumentNullException(nameof(actors));
            for (int i = 0; i < actors.Count; ++i)
                if (actors[i].Radius <= 0) throw new ArgumentException("Uninitialized actor.", nameof(actors));
            Advance(delta, speaker, actors, open, weather, social, canObserve);
        }

        private void Advance(float delta, Point player, IReadOnlyList<StreetBody> actors, int open,
            float weather, bool social, Func<int, int, bool> canObserve)
        {
            if (!Finite(delta) || delta < 0 || !player.Valid || open < 0 || !Finite(weather) || weather < 0 || weather > 1)
                throw new ArgumentOutOfRangeException(nameof(delta));
            _timeDebt += Math.Min(delta, .5f);
            while (_timeDebt + 1e-9 >= Step)
            {
                _timeDebt = Math.Max(0, _timeDebt - Step);
                Simulate(player, actors, open, weather, social, canObserve);
            }
        }

        private void Simulate(Point player, IReadOnlyList<StreetBody> actors, int open,
            float weather, bool social, Func<int, int, bool> canObserve)
        {
            if (_field != null && _field.Inbox.Time > _tick + 1)
                throw new InvalidOperationException("The incident clock ran ahead of the street.");
            _tick++;
            int n = Count;
            for (int i = 0; i < n; i++)
            {
                Walker w = _walkers[i];
                if (w.OffStreet) continue;
                if (w.Observer != null) w.Observer.BeforeStep = w.Facing;
                w.Prev = w.At;
                w.Next = w.At;
                w.Timer -= Step;
                w.ChatDelay -= Step;
                w.Glance -= Step;
                w.Attention -= Step;
                w.Rethink -= Step;
                w.HoldSide -= Step;
            }
            if (_field != null)
            {
                for (int k = 0; k < n; ++k)
                {
                    int i = (int)((_tick + k) % n);
                    if (!_walkers[i].OffStreet) React(i, _walkers[i], open);
                }
            }
            // 轮换先选权，避免入口低编号角色长时间占住有限席位。
            for (int k = 0; k < n; k++)
            {
                int i = (int)((_tick + k) % n);
                Walker w = _walkers[i];
                if (w.OffStreet || w.Engaged) continue;
                if (FollowResponse(i, w, player, actors, open, weather, canObserve)) continue;
                if (!w.IsMobile)
                {
                    Attend(w, player);
                    continue;
                }
                if (w.Partner >= 0)
                {
                    var other = _walkers[w.Partner];
                    if (w.Timer > 0 && social && (weather < .7f || UnderSameRoof(w, other)) && (actors != null || (w.At - player).LengthSquared > 1.64f))
                    {
                        w.Facing = (other.At - w.At).Unit;
                        continue;
                    }
                    w.Partner = other.Partner = -1;
                    w.Timer = other.Timer = 0;
                    w.Motion = other.Motion = State.Walking;
                }
                if (w.Aim >= 0 && w.Rethink <= 0 && (open & _sites[w.Aim].Activity) == 0)
                    Release(i, w, .05f);
                if (w.Motion == State.Visiting)
                {
                    if (w.Timer <= 0) Release(i, w, .14f + .2f * w.Sample());
                    else if (actors == null && (w.At - player).LengthSquared < 1.16f) Release(i, w, .05f);
                    else continue;
                }
                if (w.Aim >= 0 && _owners[w.Aim] >= 0 && _owners[w.Aim] != i)
                    Release(i, w, .5f);
                if (w.Aim < 0 && w.Timer <= 0) Choose(i, w, open, weather, actors == null);
                if (w.Aim < 0) continue;
                if (social && w.ChatDelay <= 0 && (weather < .64f || w.ShelterGroup>0) && (i + _tick) % 17 == 0 && TryMeet(i, w, player,weather >= .64f)) continue;
                Walk(i, w, player, actors, weather, canObserve);
            }
            for (int i = 0; i < n; i++)
            {
                var w = _walkers[i];
                if (w.OffStreet) continue;
                if (w.Observer != null) w.Facing = Turn(w.Observer.BeforeStep, w.Facing);
                var delta = w.Next - w.At;
                w.At = w.Next;
                w.Distance += delta.Length;
                w.Velocity = delta * (1 / Step);
            }
        }

        private void Attend(Walker w, Point player)
        {
            if (w.Glance > 0) return;
            w.Glance = .22f + .36f * w.Sample();
            var nearest = player - w.At;
            float best = nearest.LengthSquared;
            if (best > 8.5f)
            {
                best = 5.9f;
                nearest = default;
                foreach (Walker guest in _walkers)
                {
                    if (guest.OffStreet || !guest.IsMobile || guest.Surface != w.Surface) continue;
                    var d = guest.At - w.At;
                    if (d.LengthSquared > best) continue;
                    best = d.LengthSquared;
                    nearest = d;
                }
            }
            if (nearest.LengthSquared > .056f)
            {
                w.Facing = nearest.Unit;
                w.Attention = .85f;
            }
            else if (w.Attention <= 0 && w.Timer <= 0)
            {
                var along = w.Sample();
                w.Facing = along < .66f ? w.BaseLook : new Point(along > .83f ? 1 : -1, 0);
                w.Timer = 2.11f + 3.76f * w.Sample();
            }
        }

        public int Greet(Point player, float radius)
        {
            if (!player.Valid || !Finite(radius) || radius <= 0) throw new ArgumentOutOfRangeException(nameof(radius));
            int id = -1;
            float best = radius * radius;
            for (int i = 0; i < Count; i++)
            {
                var w = _walkers[i];
                float d2 = (w.At - player).LengthSquared;
                if (w.OffStreet || d2 >= best || w.Engaged || InResponse(w) || w.Partner >= 0 || d2 < .01f) continue;
                best = d2;
                id = i;
            }
            if (id < 0) return -1;
            var actor = _walkers[id];
            if (actor.IsMobile) Release(id, actor, 2.14f);
            actor.Facing = (player - actor.At).Unit;
            actor.Attention = 2.14f;
            Greetings++;
            return id;
        }
        /// <summary>与呈现层选定的可见居民交谈。只有该人停止排队，其余街坊照常活动。</summary>
        public bool TryEngage(int id, Point listener, float radius)
        {
            if (!listener.Valid || !Finite(radius) || radius <= 0) throw new ArgumentOutOfRangeException(nameof(radius));
            var w = _walkers[id];
            var direction = listener - w.At;
            if (w.OffStreet || w.Engaged || InResponse(w) || w.Partner >= 0 || direction.LengthSquared > radius * radius) return false;
            if (w.IsMobile) Release(id, w, 0);
            if (direction.LengthSquared > .001f) w.Facing = direction.Unit;
            w.Engaged = true;
            w.Velocity = default;
            w.Attention = 1.1f;
            Greetings++;
            return true;
        }

        public void Disengage(int id)
        {
            Walker w = _walkers[id];
            if (!w.Engaged) return;
            w.Engaged = false;
            w.Timer = .42f;
            w.Attention = .47f;
        }

        /// <summary>在日程切换时尝试指派一次访问。目标占用、活动关闭、聊天中或超出活动范围时保持原计划。</summary>
        public bool TryAssignVisit(int id, int site, int open)
        {
            if ((uint)site >= _sites.Length) throw new ArgumentOutOfRangeException(nameof(site));
            if (open < 0) throw new ArgumentOutOfRangeException(nameof(open));
            var w = _walkers[id];
            if (w.OffStreet || !w.IsMobile || w.Engaged || InResponse(w) || w.Partner >= 0 || _owners[site] >= 0
                || (_sites[site].Activity & open) == 0 || _cost[w.Home, site] > w.Range
                || _hop[w.Home, site] < 0 || Stationed(_sites[site].Position, w.Radius)) return false;
            Release(id, w, 0f);
            Reserve(id, w, site);
            Appointments++;
            return true;
        }

        /// <summary>Walk without booking the site remotely. Verify actual arrival before performing work.</summary>
        public bool TryApproach(int id, int site, int open)
        {
            if ((uint)site >= _sites.Length || open < 0) throw new ArgumentOutOfRangeException(nameof(site));
            var w = _walkers[id];
            if (w.OffStreet || !w.IsMobile || w.Engaged || InResponse(w) || w.Partner >= 0 || _owners[site] >= 0 ||
                (_sites[site].Activity & open) == 0 || _cost[w.Home, site] > w.Range ||
                _hop[w.Home, site] < 0 || Stationed(_sites[site].Position, w.Radius)) return false;
            Release(id, w, 0);
            Reserve(id, w, site, false);
            return true;
        }

        private bool Stationed(Point p, float radius)
        {
            foreach (var other in _walkers)
            {
                if (other.OffStreet || other.IsMobile) continue;
                float r = (radius + other.Radius) * .884f;
                if ((p - other.At).LengthSquared < r * r) return true;
            }
            return false;
        }

        private void Choose(int id, Walker w, int open, float weather, bool reserve)
        {
            Decisions++;
            float best = -Infinity;
            int aim = -1;
            for (int j = 0; j < _sites.Length; j++)
            {
                var site = _sites[j];
                if (j == w.Node || _owners[j] >= 0 || _hop[w.Node, j] < 0 || _cost[w.Home, j] > w.Range) continue;
                int available = open & site.Activity;
                if (available == 0) continue;
                float distance = _cost[w.Node, j];
                // 居民有自己的职业偏好。避雨和散步都要考虑路程，稍微偏向还没去过的地方。
                float fit = (available & w.Interests) != 0 ? 2.06f : .18f;
                float priority = fit + (w.Shielded ? .4f : w.SeekingRoof ? 12f : 4.8f) * weather * site.Shelter + w.Sample() * 4f
                    - Math.Abs(distance - 8.4f) * .119f - (w.Former == j ? 2.43f : 0);
                if (priority <= best || Stationed(site.Position, w.Radius)) continue;
                best = priority;
                aim = j;
            }
            if (aim < 0)
            {
                w.Timer = .57f + .4f * w.Sample();
                w.Motion = State.Waiting;
                return;
            }
            Reserve(id, w, aim, reserve);
        }

        private void Reserve(int id, Walker w, int aim, bool reserve = true)
        {
            if (reserve) _owners[aim] = id;
            w.Aim = aim;
            w.Hop = (_sites[w.Node].Position - w.At).LengthSquared > 1.31f ? w.Node : _hop[w.Node, aim];
            w.Best = Infinity;
            w.Blocked = 0;
            w.Rethink = .34f;
            w.Motion = State.Walking;
        }

        private void Release(int id, Walker w, float pause)
        {
            if (w.Aim >= 0 && _owners[w.Aim] == id)
            {
                _owners[w.Aim] = -1;
                w.Former = w.Aim;
            }
            w.Aim = -1;
            w.Node = NearestConnected(w);
            w.Timer = pause;
            w.Motion = State.Waiting;
        }

        private int NearestConnected(Walker w)
        {
            int nearest = w.Node;
            float score = Infinity;
            for (int i = 0; i < _sites.Length; i++)
            {
                float d = (_sites[i].Position - w.At).LengthSquared;
                if (d >= score || _hop[w.Home, i] < 0) continue;
                score = d;
                nearest = i;
            }
            return nearest;
        }

        private bool TryMeet(int id, Walker w, Point player,bool requireRoof)
        {
            if (w.Sample() > .66f || (w.At - player).LengthSquared < 4.15f) return false;
            for (int j = 0; j < Count; j++)
            {
                var b = _walkers[j];
                if (j == id || b.OffStreet || w.Surface != b.Surface || requireRoof && !UnderSameRoof(w,b) || !b.IsMobile || InResponse(b) || b.Partner >= 0 || b.Motion != State.Walking
                    || b.Aim < 0 || b.ChatDelay > 0 || (b.At - player).LengthSquared < 3.15f) continue;
                var diff = b.At - w.At;
                if (diff.LengthSquared < 1.07f || diff.LengthSquared > 2.67f
                    || Point.Dot(diff, w.Facing) < -.074f || (b.Interests & w.Interests) == 0) continue;
                w.Partner = j;
                b.Partner = id;
                w.Motion = b.Motion = State.Chatting;
                w.Timer = b.Timer = 1.621f + w.Sample() * 2.67f;
                w.ChatDelay = b.ChatDelay = 11.3f + w.Sample() * 9.4f;
                w.Facing = diff.Unit;
                b.Facing = w.Facing * -1;
                b.Next = b.At;
                Conversations++;
                return true;
            }
            return false;
        }

        private void Walk(int id, Walker w, Point player, IReadOnlyList<StreetBody> actors,
            float weather, Func<int, int, bool> canObserve)
        {
            var gap = _sites[w.Hop].Position - w.At;
            bool final = w.Aim == w.Hop;
            float distance = gap.Length;
            if (distance < (final ? .348f : .621f) || (!final && CanRoundCorner(w, distance)))
            {
                w.Node = w.Hop;
                if (final)
                {
                    if (_owners[w.Aim] >= 0 && _owners[w.Aim] != id)
                    {
                        Release(id, w, .5f);
                        return;
                    }
                    _owners[w.Aim] = id;
                    var place = _sites[w.Aim];
                    Arrivals++;
                    w.Visits++;
                    if (weather > .51f && place.Shelter > .52f) WeatherVisits++;
                    w.Motion = State.Visiting;
                    w.Timer = place.Stay * (.692f + .714f * w.Sample()) * (1 + weather * place.Shelter * .64f);
                    if (place.Look.LengthSquared > .001f) w.Facing = place.Look.Unit;
                    return;
                }
                w.Hop = _hop[w.Node, w.Aim];
                w.Best = Infinity;
                w.Blocked = 0;
                gap = _sites[w.Hop].Position - w.At;
                distance = gap.Length;
            }
            if (distance < w.Best - .072f)
            {
                w.Best = distance;
                w.Blocked = 0;
            }
            else w.Blocked += Step;
            if (w.Blocked > 3.72f)
            {
                Stalls++;
                Release(id, w, .1f + w.Sample() * .54f);
                return;
            }

            var forward = gap.Unit;
            var right = new Point(forward.Y, -forward.X);
            Point steering = forward;
            bool yield = false;
            for (int j = 0; j < Count; j++)
            {
                if (id == j) continue;
                var b = _walkers[j];
                if (b.OffStreet || w.Surface != b.Surface) continue;
                var d = w.At - b.At;
                if (d.LengthSquared > 3.85f) continue;
                float radius = w.Radius + b.Radius;
                float speed = b.IsMobile ? 1.04f : 1.22f;
                ApplySeparation(d, forward, right, radius, speed, ref steering);
            }
            var toActor = w.At - player;
            if (actors == null && toActor.LengthSquared < 4.91f)
            {
                if (w.Motion != State.Yielding) Detours++;
                yield = true;
                ApplySeparation(toActor, forward, right, w.Radius + .708f, 2.17f, ref steering);
            }
            else if (actors != null)
            {
                yield = RespondToActors(id, w, forward, right, actors, canObserve, ref steering);
                if (yield && w.Motion != State.Yielding) Detours++;
            }
            if (w.Blocked >= .498f)
            {
                steering = FindPassage(w, forward, right, player, actors, canObserve, id);
                if (!w.Searching)
                {
                    AssistedTurns++;
                    w.Searching = true;
                }
            }
            else w.Searching = false;
            float speedLimit = w.Pace * (w.PersonalWeather ? w.WeatherSpeed*.01f : 1 + weather * .142f);
            if (w.Observer != null && w.Observer.Travelling &&
                w.Observer.Intent.Action != WitnessAction.MakeRoom)
                speedLimit *= 1.32f + (100 - w.Observer.Profile.Courage) * .0018f;
            if (final && !yield) speedLimit *= Math.Min(1, .18f + distance);
            Point desired = steering * (speedLimit / Math.Max(.97f, steering.Length));
            Point velocity = w.Velocity + (desired - w.Velocity) * (yield ? .54f : .367f);
            Point step = velocity * Step;
            var next = w.At + step;
            if (!Valid(next))
            {
                var slide = w.At + new Point(step.X, 0);
                var along = w.At + new Point(0, step.Y);
                next = Valid(slide) && (!Valid(along) || Math.Abs(step.X) >= Math.Abs(step.Y)) ? slide
                    : Valid(along) ? along : w.At;
            }
            w.Motion = yield ? State.Yielding : State.Walking;
            w.Next = next;
            if (velocity.LengthSquared > .074f)
            {
                Point facing = velocity.Unit;
                w.Facing = Point.Dot(w.Facing, facing) < -.61f ? facing : (w.Facing * .516f + facing * .484f).Unit;
            }
        }

        // 相邻路段均可通行时平滑切角，窄门与柱角仍强制沿折线行走。
        private bool CanRoundCorner(Walker w, float distance)
        {
            if (distance > 1.64f || InResponse(w)) return false;
            int next = _hop[w.Hop, w.Aim];
            if (next < 0 || next == w.Hop) return false;
            var toward = _sites[next].Position - w.At;
            if ((_sites[next].Position - _sites[w.Hop].Position).Length < toward.Length - .33f) return false;
            if (_allowed == null) return true;
            if (toward.Length > 25) return false;
            int samples = Math.Max(1, (int)Math.Ceiling(toward.Length / .19f));
            for (int j = 1; j < samples; j++)
                if (!Valid(w.At + toward * ((float)j / samples))) return false;
            return true;
        }

        // 前方长时间没有进展时，在网络切线方向的两侧比较可走距离和人流空间。
        private static bool RespondToActors(int id, Walker w, Point forward, Point right,
            IReadOnlyList<StreetBody> actors, Func<int, int, bool> canObserve, ref Point steering)
        {
            var self = new StreetBody(w.At.X, w.At.Y, forward.X * w.Pace, forward.Y * w.Pace,
                w.Radius, w.Radius + .12f, w.Surface);
            var risk = 0f;
            int mostUrgent = -1;
            StreetEncounter forecast = default;
            for (int index = 0; index < actors.Count; index++)
            {
                var body = actors[index];
                if (body.Surface != w.Surface || (canObserve != null && !canObserve(id, index))) continue;
                var candidate = StreetEncounter.Predict(self, body, .85f);
                if (candidate.Risk <= risk) continue;
                risk = candidate.Risk;
                mostUrgent = index;
                forecast = candidate;
            }
            if (mostUrgent < 0) return false;
            var target = actors[mostUrgent];
            var away = w.At - new Point(target.X, target.Z);
            if (forecast.Response == EncounterResponse.Contact)
            {
                float along = Point.Dot(steering, away.Unit);
                if (along < 0) steering -= away.Unit * along;
                steering += away.Unit * .33f;
                return true;
            }
            if (forecast.Response == EncounterResponse.Ease)
            {
                steering *= 1 - .42f * risk;
                return false;
            }
            if (w.HoldSide <= 0)
                w.PassingSide = Point.Dot(away, right) < -.05f ? -1 : 1;
            w.HoldSide = .38f;
            steering += right * (w.PassingSide * risk * 1.23f) - forward * (.47f * risk);
            return true;
        }

        private Point FindPassage(Walker w, Point forward, Point right, Point player,
            IReadOnlyList<StreetBody> actors, Func<int, int, bool> canObserve, int id)
        {
            Point best = forward;
            float value = -Infinity;
            float side = w.Blocked < 1.83f ? 1 : -1;
            for (int k = 0; k < 7; k++)
            {
                float a = k == 0 ? 0 : (k % 2 == 1 ? 1 : -1) * ((k + 1) / 2) * .64f;
                var direction = forward * (float)Math.Cos(a) + right * (float)Math.Sin(a);
                int walkable = 0;
                for (int j = 1; j <= 6; j++)
                {
                    var predicted = w.At + direction * (.149f * j);
                    if (!Valid(predicted)) break;
                    walkable++;
                }
                if (walkable == 0) continue;
                var p = w.At + direction * (.127f * walkable);
                float quality = walkable * .276f + Point.Dot(direction, forward) * 1.4f + side * a * .099f;
                if (actors == null) quality -= Math.Max(0, 1.43f - (p - player).LengthSquared) * 2;
                else for (int index = 0; index < actors.Count; ++index)
                {
                    var body = actors[index];
                    if (body.Surface != w.Surface || (canObserve != null && !canObserve(id, index))) continue;
                    var offset = p - new Point(body.X, body.Z);
                    float min = body.Radius + w.Radius;
                    quality -= Math.Max(0, min * min - offset.LengthSquared) * 2;
                }
                foreach (var other in _walkers)
                {
                    if (w == other || other.OffStreet || w.Surface != other.Surface) continue;
                    Point gap = p - other.At;
                    if (gap.LengthSquared > 2.41f) continue;
                    gap -= other.Velocity * .153f;
                    float space = w.Radius + other.Radius;
                    quality -= Math.Max(0, space * space - gap.LengthSquared) * (other.IsMobile ? 1.46f : 2.49f);
                }
                if (quality <= value) continue;
                value = quality;
                best = direction;
            }
            return best;
        }

        private static void ApplySeparation(Point away, Point forward, Point right,
            float radius, float strength, ref Point steering)
        {
            float d2 = away.LengthSquared;
            float distance = (float)Math.Sqrt(d2);
            float along = -Point.Dot(away, forward);
            float side = Point.Dot(away, right);
            if (distance < radius)
                steering += (d2 < .0001f ? right : away.Unit) * ((radius - distance) * 3.6f * strength);
            if (along <= 0 || along >= radius + .75f || Math.Abs(side) >= radius) return;
            float fraction = Math.Min(1, (radius + .75f - along) * .98f) * (1 - Math.Abs(side) / radius);
            steering += right * ((side < -.13f ? -1 : 1) * fraction * 1.994f * strength);
            steering += forward * (-.594f * fraction);
        }

        /// <summary>释放占位和临时交谈，保留地点拓扑，以便重新装载本街区。</summary>
        public void Clear()
        {
            _walkers.Clear();
            _field = null;
            for (int i = 0; i < _owners.Length; i++) _owners[i] = -1;
            _timeDebt = 0;
            _tick = 0;
            Appointments = Arrivals = Conversations = WeatherVisits = Stalls = AssistedTurns = Detours = Greetings = Decisions = 0;
        }
    }
}
