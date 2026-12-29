using System;
using ZeroEngine.AI.Life;

namespace ZeroEngine.AI.NPCSchedule
{
    public sealed partial class SettlementSimulation
    {
        /// <summary>Durable street state only. The caller supplies the same authored graph, profile
        /// bindings and scene checks. Never persist engine objects, live controls or transport tokens.</summary>
        [Serializable]
        public sealed class StreetRecord
        {
            public int Format, Arrivals, Conversations, Detours, WeatherVisits, Stalls, AssistedTurns,
                Greetings, Decisions, Appointments;
            public string Layout;
            public uint Seed;
            public long Tick;
            public double Remainder;
            public PedestrianRecord[] People;
            public int[] Owners;
            public bool HasField;
            public IncidentArchive Incidents;
        }

        [Serializable]
        public struct Coordinates
        {
            public float X, Y;
            internal Coordinates(Point p) { X = p.X; Y = p.Y; }
            internal Point Read()
            {
                var value = new Point(X, Y);
                if (!value.Valid) throw new ArgumentException("Invalid street coordinates.");
                return value;
            }
        }

        [Serializable]
        public struct PedestrianRecord
        {
            public Coordinates At, Previous, Velocity, Facing;
            public float Distance, Timer, ChatDelay, Attention, Glance, Blocked, Best, Rethink, PassingSide, HoldSide;
            public bool Searching, PersonalWeather, SeekingRoof, Shielded, OffStreet, Observing;
            public int ShelterGroup, WeatherSpeed, Surface, Node, Home, Aim, Hop, Former, Partner, Visits;
            public State Motion;
            public uint Seed;
            public WitnessSnapshot Mind;
            public int Region, Original, Goal;
            public bool MayInterrupt, MayResume, Holding, Travelling, Denied;
            public long Retry;
            public Coordinates Look, GoalSource;
            public float Elevation;
        }

        public IncidentInbox Incidents => _field?.Inbox;
        public bool IsPresent(int id) => !_walkers[id].OffStreet;

        /// <summary>Give control to an external journey at the current foot. Leave a busy actor alone.
        /// The street cannot book, move, greet or perceive through an absent person's old body.</summary>
        public bool TryDepart(int id)
        {
            var w = _walkers[id];
            if (w.OffStreet || w.Engaged || InResponse(w) || w.Partner >= 0 ||
                w.Observer != null && w.Observer.Mind.Current.Phase != WitnessPhase.Routine) return false;
            if (w.IsMobile) Release(id, w, .18f);
            w.OffStreet = true;
            w.Velocity = default;
            w.Prev = w.Next = w.At;
            w.Attention = 0;
            return true;
        }

        /// <summary>A journey can only return to its exact departure point, after physical arrival.</summary>
        public bool TryReturn(int id, Point actual)
        {
            var w = _walkers[id];
            if (!w.OffStreet || !actual.Valid || (actual - w.At).LengthSquared > .000004f) return false;
            w.OffStreet = false;
            return true;
        }

        public StreetRecord CaptureStreet(string layout)
        {
            if (string.IsNullOrWhiteSpace(layout)) throw new ArgumentException(nameof(layout));
            var records = new PedestrianRecord[Count];
            for (int i = 0; i < records.Length; i++)
            {
                var w = _walkers[i];
                if (w.Engaged) throw new InvalidOperationException("End the interaction before saving.");
                ref var p = ref records[i];
                p.At = new Coordinates(w.At);
                p.Previous = new Coordinates(w.Prev);
                p.Velocity = new Coordinates(w.Velocity);
                p.Facing = new Coordinates(w.Facing);
                p.Distance = w.Distance;
                p.Timer = w.Timer;
                p.ChatDelay = w.ChatDelay;
                p.Attention = w.Attention;
                p.Glance = w.Glance;
                p.Blocked = w.Blocked;
                p.Best = w.Best == Infinity ? -1 : w.Best;
                p.Rethink = w.Rethink;
                p.PassingSide = w.PassingSide;
                p.HoldSide = w.HoldSide;
                p.Searching = w.Searching;
                p.PersonalWeather = w.PersonalWeather;
                p.SeekingRoof = w.SeekingRoof;
                p.Shielded = w.Shielded;
                p.OffStreet = w.OffStreet;
                p.ShelterGroup = w.ShelterGroup;
                p.WeatherSpeed = w.WeatherSpeed;
                p.Surface = w.Surface;
                p.Node = w.Node;
                p.Home = w.Home;
                p.Aim = w.Aim;
                p.Hop = w.Hop;
                p.Former = w.Former;
                p.Partner = w.Partner;
                p.Visits = w.Visits;
                p.Motion = w.Motion;
                p.Seed = w.Seed;
                var observer = w.Observer;
                if (observer == null) continue;
                p.Observing = true;
                p.Mind = observer.Mind.Capture();
                if (w.OffStreet || p.Mind.Phase == WitnessPhase.Routine) p.Mind.Time = _tick;
                p.Region = observer.Region;
                p.Original = observer.Original;
                p.Goal = observer.Goal;
                p.MayInterrupt = observer.MayInterrupt;
                p.MayResume = observer.MayResume;
                p.Holding = observer.Holding;
                p.Travelling = observer.Travelling;
                p.Denied = observer.Blocked;
                p.Retry = observer.Retry;
                p.Look = new Coordinates(observer.Look);
                p.GoalSource = new Coordinates(observer.GoalSource);
                p.Elevation = observer.Elevation;
                // Facts arriving between ticks belong in the host's pending delivery queue.
                // A checkpoint must never join a new incident revision to an old mind.
                if (p.Mind.Time != _tick || _field.Inbox.Time > _tick)
                    throw new InvalidOperationException("Capture at a completed street tick.");
                if (p.Mind.Phase != WitnessPhase.Routine)
                    WitnessResponse.Restore(_field.Inbox, observer.Profile, _field.Rules, p.Mind);
            }
            return new StreetRecord {
                Format = 1, Layout = layout, Seed = _seed, Tick = _tick, Remainder = _timeDebt,
                Arrivals = Arrivals, Conversations = Conversations, Detours = Detours, WeatherVisits = WeatherVisits,
                Stalls = Stalls, AssistedTurns = AssistedTurns, Greetings = Greetings, Decisions = Decisions,
                Appointments = Appointments, People = records, Owners = (int[])_owners.Clone(),
                HasField = _field != null, Incidents = _field?.Inbox.Capture()
            };
        }

        /// <summary>Restore into a fresh, unshared simulation. All rows and reservations are checked
        /// before a single live value is changed. Attach event delivery only after this method returns.</summary>
        public void RestoreStreet(string layout, StreetRecord saved)
        {
            if (_tick != 0 || _timeDebt != 0 || _field != null && _field.Inbox.Count != 0)
                throw new InvalidOperationException("Restore requires a new simulation.");
            if (saved == null || saved.Format != 1 || string.IsNullOrWhiteSpace(layout) || saved.Layout != layout ||
                saved.Seed != _seed || saved.Tick < 0 || saved.Tick > long.MaxValue / 2 ||
                !(saved.Remainder >= 0 && saved.Remainder < Step) || saved.People == null || saved.People.Length != Count ||
                saved.Owners == null || saved.Owners.Length != SiteCount || saved.HasField != (_field != null) ||
                saved.Arrivals < 0 || saved.Conversations < 0 || saved.Detours < 0 || saved.WeatherVisits < 0 ||
                saved.Stalls < 0 || saved.AssistedTurns < 0 || saved.Greetings < 0 || saved.Decisions < 0 || saved.Appointments < 0)
                throw new ArgumentException("Different street layout, clock or actor count.");
            var inbox = _field == null ? null : IncidentInbox.Restore(_field.Inbox.Session, _field.Inbox.Capacity, saved.Incidents);
            if (inbox != null && inbox.Time > saved.Tick) throw new ArgumentException("Incident clock ahead of street.");
            var incoming = new Walker[Count];
            var goals = new int[SiteCount];
            for (int s = 0; s < SiteCount; s++)
            {
                goals[s] = -1;
                int who = saved.Owners[s];
                if (who < -1 || who >= Count || who >= 0 && saved.People[who].Aim != s)
                    throw new ArgumentException("Orphan street reservation.");
            }
            for (int i = 0; i < Count; i++)
            {
                var original = _walkers[i];
                ref var p = ref saved.People[i];
                if (p.Home != original.Home || p.Observing != (original.Observer != null) ||
                    (uint)p.Node >= SiteCount || (uint)p.Hop >= SiteCount ||
                    p.Aim < -1 || p.Aim >= SiteCount || p.Former < -1 || p.Former >= SiteCount ||
                    p.Partner < -1 || p.Partner >= Count || p.Partner == i ||
                    p.Partner >= 0 && saved.People[p.Partner].Partner != i ||
                    (uint)p.Motion > (int)State.Yielding || (p.Partner >= 0) != (p.Motion == State.Chatting) ||
                    (p.Motion == State.Home) == original.IsMobile ||
                    (p.Aim < 0) != (p.Motion == State.Home || p.Motion == State.Waiting) ||
                    p.Aim >= 0 && (_sites[p.Aim].Activity == 0 || _hop[p.Node, p.Aim] < 0 ||
                        _hop[p.Hop, p.Aim] < 0 || p.Motion == State.Visiting && saved.Owners[p.Aim] != i) ||
                    p.Seed == 0 || p.ShelterGroup < 0 || p.WeatherSpeed < 1 || p.WeatherSpeed > 100 ||
                    p.Visits < 0 || !Finite(p.Distance) || p.Distance < 0 || !Finite(p.Timer) || !Finite(p.ChatDelay) ||
                    !Finite(p.Attention) || !Finite(p.Glance) || !Finite(p.Blocked) || p.Blocked < 0 || !Finite(p.Best) ||
                    p.Best < 0 && p.Best != -1 || !Finite(p.Rethink) || !Finite(p.PassingSide) || !Finite(p.HoldSide) ||
                    p.OffStreet && p.Aim != -1)
                    throw new ArgumentException("Invalid saved pedestrian " + i);
                var at = p.At.Read();
                var prev = p.Previous.Read();
                var velocity = p.Velocity.Read();
                var facing = p.Facing.Read();
                if (original.IsMobile ? (!Valid(at) || !Valid(prev)) :
                    ((at - original.At).LengthSquared > .000004f || (prev - original.At).LengthSquared > .000004f))
                    throw new ArgumentException("Position outside the authored street.");
                if (facing.LengthSquared > 1.01f || !Finite(velocity.LengthSquared) ||
                    p.OffStreet && ((at - prev).LengthSquared != 0 || velocity.LengthSquared != 0))
                    throw new ArgumentException("Invalid motion at handoff.");
                var next = incoming[i] = new Walker {
                    At = at, Prev = prev, Next = at, Velocity = velocity, Facing = facing, BaseLook = original.BaseLook,
                    Home = p.Home, Radius = original.Radius, Range = original.Range, Pace = original.Pace,
                    Interests = original.Interests, Motion = p.Motion, Seed = p.Seed, Node = p.Node, Aim = p.Aim,
                    Hop = p.Hop, Former = p.Former, Partner = p.Partner, Visits = p.Visits, Surface = p.Surface,
                    Distance = p.Distance, Timer = p.Timer, ChatDelay = p.ChatDelay, Attention = p.Attention,
                    Glance = p.Glance, Blocked = p.Blocked, Best = p.Best == -1 ? Infinity : p.Best,
                    Rethink = p.Rethink, Searching = p.Searching, PassingSide = p.PassingSide, HoldSide = p.HoldSide,
                    PersonalWeather = p.PersonalWeather, ShelterGroup = p.ShelterGroup, WeatherSpeed = p.WeatherSpeed,
                    SeekingRoof = p.SeekingRoof, Shielded = p.Shielded, OffStreet = p.OffStreet
                };
                if (!p.Observing) continue;
                if (p.Region < 0 || p.Original < -1 || p.Original >= SiteCount || p.Goal < -1 || p.Goal >= SiteCount ||
                    p.Goal >= 0 && (goals[p.Goal] >= 0 || _field.Places[p.Goal] == ResponsePlace.None || !p.Holding) ||
                    p.Travelling && p.Goal < 0 || !Finite(p.Elevation) || p.Retry < 0 || p.Mind.Time != saved.Tick ||
                    p.OffStreet && (p.Mind.Phase != WitnessPhase.Routine || p.Holding || p.Mind.Participating))
                    throw new ArgumentException("Invalid response destination or witness time.");
                if (p.Goal >= 0) goals[p.Goal] = i;
                var profile = original.Observer.Profile;
                var mind = WitnessResponse.Restore(inbox, profile, _field.Rules, p.Mind);
                next.Observer = new Witness {
                    Mind = mind, Profile = profile, Intent = mind.Current, Participating = mind.Participating,
                    Region = p.Region, Original = p.Original, Goal = p.Goal, MayInterrupt = p.MayInterrupt,
                    MayResume = p.MayResume, Holding = p.Holding, Travelling = p.Travelling, Blocked = p.Denied,
                    Retry = p.Retry, Look = p.Look.Read(), GoalSource = p.GoalSource.Read(), Elevation = p.Elevation,
                    BeforeStep = facing
                };
            }
            if (_field != null) { _field.Inbox = inbox; _field.Approaching = goals; }
            for (int i = 0; i < Count; i++) _walkers[i] = incoming[i];
            Array.Copy(saved.Owners, _owners, SiteCount);
            _tick = saved.Tick;
            _timeDebt = saved.Remainder;
            Arrivals = saved.Arrivals;
            Conversations = saved.Conversations;
            Detours = saved.Detours;
            WeatherVisits = saved.WeatherVisits;
            Stalls = saved.Stalls;
            AssistedTurns = saved.AssistedTurns;
            Greetings = saved.Greetings;
            Decisions = saved.Decisions;
            Appointments = saved.Appointments;
        }
    }
}
