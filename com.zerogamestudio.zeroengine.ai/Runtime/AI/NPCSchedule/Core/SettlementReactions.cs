using System;
using System.Collections.Generic;
using ZeroEngine.AI.Life;

namespace ZeroEngine.AI.NPCSchedule
{
    public sealed partial class SettlementSimulation
    {
        [Flags]
        public enum ResponsePlace { None = 0, Exit = 1, Shelter = 2, StandingRoom = 4 }

        private sealed class Witness
        {
            internal WitnessProfile Profile;
            internal WitnessResponse Mind;
            internal ReactionIntent Intent;
            internal int Region, Original = -1, Goal = -1;
            internal bool MayInterrupt = true, MayResume = true, Holding, Travelling, Blocked, Participating;
            internal long Retry;
            internal Point Look, BeforeStep, GoalSource;
            internal float Elevation;
        }

        private sealed class IncidentField
        {
            internal IncidentInbox Inbox;
            internal IIncidentConditions Conditions;
            internal ReactionRules Rules;
            internal ResponsePlace[] Places;
            internal int[] Approaching;
        }

        private IncidentField _field;

        /// <summary>Opt in for this simulation. X/Z map to the walking plane. Conditions supply real
        /// visibility, safe approach flags, affiliation and authority. No commands are dispatched here.</summary>
        public void EnableIncidents(IncidentInbox inbox, IIncidentConditions conditions, ReactionRules rules,
            IReadOnlyList<ResponsePlace> places)
        {
            if (_field != null) throw new InvalidOperationException("An incident field is already attached.");
            if (inbox == null || conditions == null || rules == null || places == null ||
                places.Count != _sites.Length || rules.TicksPerSecond != 20 || inbox.Time > Ticks)
                throw new ArgumentException("Expected one role per site and the same 20 Hz simulation clock.");
            var field = new IncidentField
            {
                Inbox = inbox, Rules = rules, Conditions = conditions, Places = new ResponsePlace[places.Count],
                Approaching = new int[places.Count]
            };
            for (int i = 0; i < places.Count; ++i)
            {
                if ((uint)places[i] > 7 || places[i] != ResponsePlace.None && _sites[i].Activity == 0)
                    throw new ArgumentException("A response destination must be a usable site.");
                field.Places[i] = places[i];
                field.Approaching[i] = -1;
            }
            _field = field;
        }

        public void RegisterWitness(int walker, in WitnessProfile profile, int region, float elevation = 0)
        {
            if (_field == null) throw new InvalidOperationException("No incident field.");
            if (region < 0 || !Finite(elevation)) throw new ArgumentOutOfRangeException(nameof(region));
            var w = _walkers[walker];
            if (w.Observer != null) throw new InvalidOperationException("Walker already bound.");
            foreach (var other in _walkers)
                if (other.Observer != null && other.Observer.Profile.Id == profile.Id)
                    throw new ArgumentException("Duplicate witness.");
            w.Observer = new Witness
            {
                Profile = profile, Mind = new WitnessResponse(_field.Inbox.Session, profile, _field.Rules),
                Region = region, Elevation = elevation
            };
        }

        /// <summary>Update when a lease, activity boundary or surface changes. Engagement always wins.</summary>
        public void SetWitnessAccess(int walker, bool mayInterrupt, bool mayResume, int region, float elevation = 0)
        {
            if (region < 0 || !Finite(elevation)) throw new ArgumentOutOfRangeException(nameof(region));
            var observer = _walkers[walker].Observer ?? throw new InvalidOperationException("No witness.");
            observer.Region = region;
            observer.Elevation = elevation;
            observer.MayInterrupt = mayInterrupt;
            observer.MayResume = mayResume;
        }

        public ReactionIntent Reaction(int walker) => _walkers[walker].Observer?.Intent ?? default;
        public bool AwaitingSafeRoute(int walker) => _walkers[walker].Observer?.Blocked == true;
        public bool Responding(int walker) => InResponse(_walkers[walker]);
        private static bool InResponse(Walker w) => w.Observer != null && (w.Observer.Holding || w.Observer.Participating);

        private static bool MovesToSafety(WitnessAction action) => action == WitnessAction.Flee ||
            action == WitnessAction.Hide || action == WitnessAction.MakeRoom || action == WitnessAction.Evacuate;

        private void Unmark(int id, Witness observer)
        {
            if (observer.Goal >= 0 && _field.Approaching[observer.Goal] == id) _field.Approaching[observer.Goal] = -1;
            observer.Goal = -1;
            observer.Travelling = false;
            observer.Blocked = false;
        }

        private void ResumeAtCurrentFoot(int id, Walker w, Witness observer, int open)
        {
            Unmark(id, observer);
            observer.Holding = false;
            if (w.IsMobile && !w.Engaged)
            {
                Release(id, w, .2f);
                if (observer.Original >= 0) TryApproach(id, observer.Original, open);
            }
            observer.Original = -1;
        }

        private void BeginResponse(int id, Walker w, Witness observer)
        {
            if (!observer.Holding)
            {
                observer.Original = w.Aim;
                if (w.Partner >= 0)
                {
                    var other = _walkers[w.Partner];
                    other.Partner = w.Partner = -1;
                    other.Motion = State.Walking;
                    other.Timer = 0;
                }
                observer.Holding = true;
            }
            Unmark(id, observer);
            if (w.IsMobile) Release(id, w, 0);
            observer.Retry = Ticks;
        }

        // Refuse graph shortcuts that cross the source of danger. A walker already inside
        // the avoidance radius can move out but cannot plan a route deeper through it.
        private bool SafeLeg(Point start, Point end, Point origin, float clearance)
        {
            Point leg = end - start;
            float square = leg.LengthSquared;
            float k = square < .00001f ? 0 : Math.Max(0, Math.Min(1, Point.Dot(origin - start, leg) / square));
            if ((start + leg * k - origin).LengthSquared + .0001f < clearance * clearance) return false;
            if (_allowed == null) return true;
            float length = leg.Length;
            if (length > 256) return false;
            int samples = Math.Max(1, (int)Math.Ceiling(length / .2f));
            for (int i = 1; i <= samples; ++i)
                if (!Valid(start + leg * ((float)i / samples))) return false;
            return true;
        }

        private bool SafePath(Walker w, int site, Point source, float clearance)
        {
            Point from = w.At;
            int hop = (_sites[w.Node].Position - w.At).LengthSquared > 1.31f ? w.Node : _hop[w.Node, site];
            for (int i = 0; i < _sites.Length && hop >= 0; i++)
            {
                var to = _sites[hop].Position;
                if (!SafeLeg(from, to, source, clearance)) return false;
                if (hop == site) return true;
                from = to;
                hop = _hop[hop, site];
            }
            return false;
        }

        private int SafeDestination(Walker w, Witness observer, int open, ResponsePlace kind)
        {
            var origin = observer.Look;
            float here = (w.At - origin).Length;
            float clearance = Math.Min(here, w.Radius + 1.2f);
            float minimum = here + (kind == ResponsePlace.StandingRoom ? .38f : 1.25f);
            int best = -1;
            float cost = Infinity;
            for (int i = 0; i < _sites.Length; i++)
            {
                if ((_field.Places[i] & kind) == 0 || i == w.Node || _owners[i] >= 0 || _field.Approaching[i] >= 0 ||
                    _hop[w.Node, i] < 0 || (_sites[i].Activity & open) == 0 || _cost[w.Home, i] > w.Range) continue;
                float away = (_sites[i].Position - origin).Length;
                if (away < minimum) continue;
                float route = _cost[w.Node, i];
                float score = route - Math.Min(away - here, 8) * .35f;
                if (score >= cost || Stationed(_sites[i].Position, w.Radius) || !SafePath(w, i, origin, clearance)) continue;
                cost = score;
                best = i;
            }
            return best;
        }

        private void PlanEscape(int id, Walker w, Witness observer, int open)
        {
            observer.Retry = Ticks + 9 + id % 11;
            if (!w.IsMobile) { observer.Blocked = true; return; }
            var request = observer.Intent.Action;
            var target = request == WitnessAction.Hide ? ResponsePlace.Shelter :
                request == WitnessAction.MakeRoom ? ResponsePlace.StandingRoom : ResponsePlace.Exit;
            int goal = SafeDestination(w, observer, open, target);
            if (goal < 0 && target == ResponsePlace.Exit)
                goal = SafeDestination(w, observer, open, ResponsePlace.Shelter);
            observer.Blocked = goal < 0;
            if (goal < 0) return;
            // This is a routing hint only. The actual site is not claimed until arrival in Walk.
            _field.Approaching[goal] = id;
            observer.Goal = goal;
            observer.GoalSource = observer.Look;
            observer.Travelling = true;
            Reserve(id, w, goal, false);
        }

        private void React(int id, Walker w, int open)
        {
            var observer = w.Observer;
            if (observer == null) return;
            var view = new WitnessView(observer.Region, new IncidentPoint(w.At.X, observer.Elevation, w.At.Y),
                new IncidentPoint(w.Facing.X, 0, w.Facing.Y), !w.Engaged && observer.MayInterrupt, observer.MayResume);
            var inbox = _field.Inbox;
            var next = observer.Mind.Advance(Ticks, inbox, view, _field.Conditions);
            observer.Intent = next;
            observer.Participating = observer.Mind.Participating;
            if (observer.Participating)
            {
                if (!observer.Holding) BeginResponse(id, w, observer);
                else if (observer.Goal >= 0)
                {
                    Unmark(id, observer);
                    if (w.IsMobile) Release(id, w, 0);
                }
                return;
            }
            if (next.Phase == WitnessPhase.Routine || next.Phase == WitnessPhase.Replanning)
            {
                if (observer.Holding) ResumeAtCurrentFoot(id, w, observer, open);
                if (next.Phase == WitnessPhase.Replanning) observer.Mind.ConfirmReplan(next.Sequence);
                return;
            }
            if (w.Engaged || !observer.MayInterrupt)
            {
                if (observer.Holding && observer.Travelling)
                {
                    Unmark(id, observer);
                    Release(id, w, 0);
                }
                return;
            }
            if (next.Phase != WitnessPhase.Responding && next.Phase != WitnessPhase.Aftermath)
            {
                observer.Blocked = false;
                if (observer.Holding && observer.Travelling && (next.Phase != WitnessPhase.Recovering ||
                    observer.Goal < 0 || (_sites[observer.Goal].Activity & open) == 0 || w.Aim != observer.Goal))
                {
                    Unmark(id, observer);
                    Release(id, w, 0);
                }
                return;
            }
            if (next.Changed || !observer.Holding) BeginResponse(id, w, observer);
            for (int i = 0; i < inbox.Count; i++)
            {
                var e = inbox[i];
                if (e.Id != next.Incident) continue;
                observer.Look = new Point(e.Position.X, e.Position.Z);
                break;
            }
            if (!MovesToSafety(next.Action)) return;
            if (observer.Goal >= 0 && ((observer.Look - observer.GoalSource).LengthSquared > 1 ||
                (_sites[observer.Goal].Activity & open) == 0 ||
                w.Aim != observer.Goal || _owners[observer.Goal] >= 0 && _owners[observer.Goal] != id))
            {
                Unmark(id, observer);
                Release(id, w, 0);
                observer.Blocked = true;
            }
            if (observer.Goal < 0 && Ticks >= observer.Retry) PlanEscape(id, w, observer, open);
        }

        private static Point Turn(Point from, Point towards)
        {
            if (towards.LengthSquared < .0001f) return from;
            Point target = towards.Unit;
            const float arc = .245f;
            if (Point.Dot(from, target) >= .97014f) return target;
            float angle = from.X * target.Y - from.Y * target.X < 0 ? -arc : arc;
            float sine = (float)Math.Sin(angle), cosine = (float)Math.Cos(angle);
            return new Point(from.X * cosine - from.Y * sine, from.X * sine + from.Y * cosine).Unit;
        }

        private bool FollowResponse(int id, Walker w, Point player, IReadOnlyList<StreetBody> actors,
            int open, float weather, Func<int, int, bool> canObserve)
        {
            var observer = w.Observer;
            if (observer == null) return false;
            if (observer.Participating) return true;
            if (!observer.Holding) return false;
            w.Attention = .22f;
            if (observer.Travelling && observer.Goal >= 0 && w.Aim == observer.Goal && w.Motion != State.Visiting &&
                (_sites[observer.Goal].Activity & open) != 0)
            {
                Walk(id, w, player, actors, weather, canObserve);
                if (w.Motion == State.Visiting) observer.Travelling = false;
            }
            else if (observer.Intent.Phase == WitnessPhase.Responding || observer.Intent.Phase == WitnessPhase.Aftermath)
                w.Facing = Turn(w.Facing, observer.Look - w.At);
            else if (!w.IsMobile && observer.Intent.Phase == WitnessPhase.Recovering)
                w.Facing = Turn(w.Facing, w.BaseLook);
            return true;
        }
    }
}
