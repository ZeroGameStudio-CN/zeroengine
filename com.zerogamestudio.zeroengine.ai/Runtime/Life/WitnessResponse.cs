using System;

namespace ZeroEngine.AI.Life
{
    /// <summary>One read-only proposal. Changed identifies an edge. Use (session,witness,sequence)
    /// to deduplicate requests. A proposal never grants, reserves, moves or completes anything.</summary>
    public readonly struct ReactionIntent
    {
        public readonly long Session, Witness, Incident, Revision, Sequence, Since, NextReview, Patient;
        public readonly WitnessPhase Phase;
        public readonly WitnessAction Action;
        public readonly IncidentEvidence Evidence;
        public readonly bool Changed;
        public bool RequestsAuthority => Action == WitnessAction.Intervene || Action == WitnessAction.Rescue ||
            Action == WitnessAction.Report;

        internal ReactionIntent(long session, long witness, long incident, long revision, long sequence, long since,
            long nextReview, long patient, WitnessPhase phase, WitnessAction action, IncidentEvidence evidence, bool changed)
        {
            Session = session;
            Witness = witness;
            Incident = incident;
            Revision = revision;
            Sequence = sequence;
            Since = since;
            NextReview = nextReview;
            Patient = patient;
            Phase = phase;
            Action = action;
            Evidence = evidence;
            Changed = changed;
        }
    }

    /// <summary>Retain one per stable witness, including while off-screen. Call at fact, control,
    /// or observation changes and at NextReview. Samples the current view, never a camera.</summary>
    public sealed partial class WitnessResponse
    {
        private readonly ReactionRules _rules;
        private readonly WitnessProfile _who;
        private readonly long _session;
        private long _time, _id, _revision, _sequence, _since, _review, _patient, _noticeAt, _lastEvidence;
        private int _danger;
        private long _resumeAt;
        private bool _interrupted;
        public bool Participating { get; private set; }

        /// <summary>State after the last confirmed transition. Reading or restoring cannot replay an edge.</summary>
        public ReactionIntent Current => new ReactionIntent(_session, _who.Id, _id, _revision, _sequence, _since,
            _review, _patient, _phase, _action, _evidence, false);
        private WitnessAction _action;
        private WitnessPhase _phase;
        private IncidentEvidence _evidence;

        public WitnessResponse(long session, in WitnessProfile witness, ReactionRules rules)
        {
            if (session <= 0 || witness.Id <= 0) throw new ArgumentException("Invalid session or witness.");
            _session = session;
            _who = witness;
            _rules = rules ?? throw new ArgumentNullException(nameof(rules));
            _review = long.MaxValue;
        }

        private static long Later(long at, int ticks) => at > long.MaxValue - ticks ? long.MaxValue : at + ticks;

        private ReactionIntent Set(long id, long revision, WitnessPhase phase, WitnessAction action, long review,
            IncidentEvidence evidence = IncidentEvidence.None, long patient = 0)
        {
            if (action != WitnessAction.Rescue) patient = 0;
            bool changed = id != _id || phase != _phase || action != _action || patient != _patient;
            if (changed)
            {
                _since = _time;
                _sequence = checked(_sequence + 1);
            }
            _id = id;
            _revision = revision;
            _phase = phase;
            _action = action;
            _patient = patient;
            _review = review;
            _evidence = evidence;
            if (action != WitnessAction.None && action != WitnessAction.Replan) _interrupted = true;
            return new ReactionIntent(_session, _who.Id, id, revision, _sequence, _since, review, patient,
                phase, action, evidence, changed);
        }

        private ReactionIntent Clear()
        {
            _danger = 0;
            _interrupted = false;
            _noticeAt = _lastEvidence = _resumeAt = 0;
            return Set(0, 0, WitnessPhase.Routine, WitnessAction.None, long.MaxValue);
        }

        /// <summary>The current owner has actually resumed or replaced the old plan from the current position.</summary>
        public bool ConfirmReplan(long sequence)
        {
            if (_phase != WitnessPhase.Replanning || _sequence != sequence) return false;
            Clear();
            return true;
        }

        private int Rank(WorldIncident item, in IncidentImpression facts)
        {
            int risk = facts.Danger;
            if (facts.Warned || facts.Has(IncidentTraits.Evacuate)) risk += 180;
            if (facts.Seen && facts.Wounded > 0 && (_who.Role & WitnessRole.Medic) != 0) risk += 12;
            if (facts.FriendlyVictim && risk < _rules.PanicThreshold) risk += 8;
            // No amount of curiosity is allowed to mask a new high-danger event.
            if (facts.Danger >= _rules.PanicThreshold) risk += 65;
            return risk * 10 + facts.Proximity + (item.Id == _id ? 42 : 0);
        }

        public ReactionIntent Advance(long now, IncidentInbox inbox, in WitnessView view, IIncidentConditions conditions)
        {
            if (inbox == null) throw new ArgumentNullException(nameof(inbox));
            if (conditions == null) throw new ArgumentNullException(nameof(conditions));
            if (inbox.Session != _session || now < _time || now < inbox.Time || now == long.MaxValue)
                throw new ArgumentException("Mismatched session or non-monotonic observation.");
            WorldIncident owner = null, best = null;
            WitnessConditions scene = default;
            IncidentImpression impression = default;
            int priority = int.MinValue;
            bool participating = false;
            for (int i = 0; i < inbox.Count; ++i)
            {
                var item = inbox[i];
                if (item.Id == _id) owner = item;
                if (item.Closed || now >= item.ExpiresAt) continue;
                if (item.Involves(_who.Id)) { participating = true; break; }
                if (item.Region != view.Region) continue;
                double limit = Math.Max(item.Range, item.SoundRange);
                if (view.Position.SquareDistance(item.Position) > limit * limit) continue;
                var context = conditions.Read(_who, view, item);
                var facts = IncidentSenses.Perceive(_who, view, item, context);
                if (facts.Evidence == IncidentEvidence.None) continue;
                int score = Rank(item, facts);
                if (score < priority || score == priority && best != null && item.Id > best.Id) continue;
                best = item;
                priority = score;
                scene = context;
                impression = facts;
            }
            _time = now;
            // A participant is already controlled by the owner of that event.
            Participating = participating;
            if (participating) return Clear();
            if (best != null)
            {
                bool fresh = _id != best.Id || _phase == WitnessPhase.Recovering ||
                    _phase == WitnessPhase.Aftermath || _phase == WitnessPhase.Assessing || _phase == WitnessPhase.Replanning;
                int latency = _rules.Delay(_who.Id, best.Id, impression);
                if (fresh)
                {
                    _noticeAt = Later(now, latency);
                    _danger = impression.Danger;
                }
                else if (_phase == WitnessPhase.Responding &&
                    (_danger < _rules.PanicThreshold && impression.Danger >= _rules.PanicThreshold ||
                     !(_action == WitnessAction.Flee || _action == WitnessAction.Hide || _action == WitnessAction.Evacuate) &&
                     impression.Warned && (_evidence & IncidentEvidence.Warning) == 0))
                    _noticeAt = Later(now, latency);
                else if (impression.Danger > _danger) _noticeAt = Math.Min(_noticeAt, Later(now, latency));
                _lastEvidence = now;
                _danger = Math.Max(_danger, impression.Danger);
                if (now < _noticeAt || !view.MayInterrupt)
                {
                    long next = now < _noticeAt ? _noticeAt : best.ExpiresAt;
                    return Set(best.Id, best.Revision, WitnessPhase.Noticing, WitnessAction.None,
                        Math.Min(next, best.ExpiresAt), impression.Evidence);
                }
                var action = _rules.Choose(_who, impression, scene.Options, false);
                return Set(best.Id, best.Revision, WitnessPhase.Responding, action, best.ExpiresAt,
                    impression.Evidence, impression.Patient);
            }
            if (_id == 0 || !_interrupted) return Clear();
            if (owner != null && !owner.Closed && owner.ExpiresAt > now && owner.Region == view.Region &&
                view.MayInterrupt && _phase == WitnessPhase.Responding && now < Later(_lastEvidence, _rules.TicksPerSecond) &&
                (_action == WitnessAction.Hide || _action == WitnessAction.Flee || _action == WitnessAction.Evacuate))
            {
                // Brief loss of sight should not flip an escape decision. No authority request is extended this way.
                return Set(_id, owner.Revision, _phase, _action, Math.Min(owner.ExpiresAt,
                    Later(_lastEvidence, _rules.TicksPerSecond)), _evidence);
            }
            return Withdraw(owner, view, conditions);
        }

        private ReactionIntent Withdraw(WorldIncident owner, in WitnessView view, IIncidentConditions conditions)
        {
            if (_phase != WitnessPhase.Recovering && _phase != WitnessPhase.Replanning)
            {
                if (view.MayInterrupt && owner != null && owner.Phase == IncidentPhase.Ended &&
                    owner.ExpiresAt > _time && owner.Region == view.Region && !owner.Involves(_who.Id) &&
                    (_phase != WitnessPhase.Aftermath || _time < _review))
                {
                    var local = conditions.Read(_who, view, owner);
                    var facts = IncidentSenses.Perceive(_who, view, owner, local);
                    if (facts.Seen)
                    {
                        var result = _rules.Choose(_who, facts, local.Options, true);
                        if (result != WitnessAction.None)
                        {
                            if (_phase == WitnessPhase.Responding || _phase == WitnessPhase.Noticing)
                                return Set(_id, owner.Revision, WitnessPhase.Assessing, WitnessAction.None,
                                    Math.Min(owner.ExpiresAt, Later(_time, _rules.Delay(_who.Id, _id, facts))), facts.Evidence);
                            if (_phase == WitnessPhase.Assessing && _time < _review)
                                return Set(_id, owner.Revision, WitnessPhase.Assessing, WitnessAction.None, _review, facts.Evidence);
                            long until = _phase == WitnessPhase.Aftermath ? _review : Later(_time, _rules.Dwell(_who.Id, _id));
                            return Set(_id, owner.Revision, WitnessPhase.Aftermath, result,
                                Math.Min(owner.ExpiresAt, until), facts.Evidence, facts.Patient);
                        }
                    }
                }
                _resumeAt = Later(_time, _rules.Recovery(_who.Id, _id, _danger));
                return Set(_id, _revision, WitnessPhase.Recovering, WitnessAction.None, _resumeAt);
            }
            if (!view.MayInterrupt || !view.MayResume || _time < _resumeAt)
                return Set(_id, _revision, WitnessPhase.Recovering, WitnessAction.None,
                    _time < _resumeAt ? _resumeAt : long.MaxValue);
            return Set(_id, _revision, WitnessPhase.Replanning, WitnessAction.Replan, long.MaxValue);
        }
    }
}
