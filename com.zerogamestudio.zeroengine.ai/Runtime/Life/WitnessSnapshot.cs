using System;

namespace ZeroEngine.AI.Life
{
    /// <summary>Bounded state for one observer. The snapshot deliberately contains neither transport
    /// handles nor any camera state. Rehydrate the authoritative incident stream before the observers.</summary>
    [Serializable]
    public struct WitnessSnapshot
    {
        public int Format, Frequency, Danger;
        public long Session, Witness, Time, Incident, Revision, Sequence, Since, Review;
        public long Patient, NoticeAt, LastEvidence, ResumeAt;
        public bool Interrupted, Participating;
        public WitnessAction Action;
        public WitnessPhase Phase;
        public IncidentEvidence Evidence;
    }

    public sealed partial class WitnessResponse
    {
        public WitnessSnapshot Capture() => new WitnessSnapshot
        {
            Format = 1, Frequency = _rules.TicksPerSecond, Danger = _danger, Time = _time,
            Session = _session, Witness = _who.Id, Incident = _id, Revision = _revision, Sequence = _sequence,
            Since = _since, Review = _review, Patient = _patient, NoticeAt = _noticeAt, LastEvidence = _lastEvidence,
            ResumeAt = _resumeAt, Interrupted = _interrupted, Participating = Participating,
            Action = _action, Phase = _phase, Evidence = _evidence
        };

        /// <summary>Build a replacement in isolation. No dispatch occurs during restore. Expired, withdrawn
        /// or superseded live facts must be processed at a simulation boundary before taking a checkpoint.</summary>
        public static WitnessResponse Restore(IncidentInbox facts, in WitnessProfile person, ReactionRules rules,
            in WitnessSnapshot saved)
        {
            if (facts == null || rules == null || saved.Format != 1 || saved.Session != facts.Session ||
                saved.Witness != person.Id || saved.Frequency != rules.TicksPerSecond || saved.Time < facts.Time ||
                saved.Time == long.MaxValue || saved.Sequence < 0 || saved.Sequence == long.MaxValue ||
                saved.Since < 0 || saved.Since > saved.Time || saved.NoticeAt < 0 || saved.ResumeAt < 0 ||
                saved.LastEvidence < 0 || saved.LastEvidence > saved.Time || saved.Review < saved.Time ||
                saved.Incident < 0 || saved.Revision < 0 || (uint)saved.Danger > 100 ||
                (uint)saved.Phase > (uint)WitnessPhase.Replanning || (uint)saved.Action > (uint)WitnessAction.Replan ||
                (uint)saved.Evidence > 15 || saved.Patient < 0 || saved.Patient == saved.Witness ||
                saved.Patient > 0 && (saved.Action != WitnessAction.Rescue ||
                    (saved.Evidence & IncidentEvidence.Identified) == 0) ||
                (saved.Evidence & IncidentEvidence.Identified) != 0 && (saved.Evidence & IncidentEvidence.Sight) == 0)
                throw new ArgumentException("Invalid witness checkpoint.");

            bool routine = saved.Phase == WitnessPhase.Routine;
            bool reconsidering = saved.Phase == WitnessPhase.Replanning;
            bool recovering = saved.Phase == WitnessPhase.Recovering;
            bool after = saved.Phase == WitnessPhase.Aftermath || saved.Phase == WitnessPhase.Assessing;
            bool acting = saved.Phase == WitnessPhase.Responding || saved.Phase == WitnessPhase.Aftermath;
            bool hasTask = saved.Action != WitnessAction.None && saved.Action != WitnessAction.Replan;
            if (routine != (saved.Incident == 0) || routine != (saved.Revision == 0) ||
                routine && (saved.Interrupted || saved.Danger != 0 || saved.Review != long.MaxValue ||
                    saved.NoticeAt != 0 || saved.LastEvidence != 0 || saved.ResumeAt != 0) ||
                !routine && (saved.Participating || saved.Sequence == 0) || acting != hasTask ||
                reconsidering != (saved.Action == WitnessAction.Replan) ||
                (routine || recovering || reconsidering) != (saved.Evidence == IncidentEvidence.None) ||
                (acting || after || recovering || reconsidering) && !saved.Interrupted ||
                reconsidering && (saved.ResumeAt > saved.Time || saved.Review != long.MaxValue) ||
                recovering && saved.ResumeAt <= saved.Since && saved.Review != long.MaxValue ||
                saved.Phase == WitnessPhase.Responding && saved.NoticeAt > saved.Time ||
                saved.Phase == WitnessPhase.Aftermath && saved.Action != WitnessAction.Inspect &&
                    saved.Action != WitnessAction.Rescue)
                throw new ArgumentException("Inconsistent reaction phase.");

            if (!routine && !recovering && !reconsidering)
            {
                WorldIncident source = null;
                for (int i = 0; i < facts.Count; i++)
                    if (facts[i].Id == saved.Incident) { source = facts[i]; break; }
                if (source == null || source.Revision != saved.Revision || source.ExpiresAt <= saved.Time ||
                    source.Involves(person.Id) || source.Phase == IncidentPhase.Withdrawn || source.Closed != after ||
                    source.OccurredAt > saved.Time || saved.Review > source.ExpiresAt)
                    throw new ArgumentException("A compatible source snapshot is required.");
                if (saved.Patient != 0)
                {
                    bool found = false;
                    for (int i = 0; i < source.ParticipantCount; ++i)
                    {
                        var p = source.ParticipantAt(i);
                        if (p.Id == saved.Patient && p.Injury == IncidentInjury.Wounded) { found = true; break; }
                    }
                    if (!found) throw new ArgumentException("Unknown rescue target.");
                }
            }
            return new WitnessResponse(facts.Session, person, rules)
            {
                _time = saved.Time, _id = saved.Incident, _revision = saved.Revision, _sequence = saved.Sequence,
                _since = saved.Since, _review = saved.Review, _patient = saved.Patient, _noticeAt = saved.NoticeAt,
                _lastEvidence = saved.LastEvidence, _resumeAt = saved.ResumeAt, _danger = saved.Danger,
                _interrupted = saved.Interrupted, Participating = saved.Participating, _action = saved.Action,
                _phase = saved.Phase, _evidence = saved.Evidence
            };
        }
    }
}
