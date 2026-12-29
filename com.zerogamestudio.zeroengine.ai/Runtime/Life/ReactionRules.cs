using System;

namespace ZeroEngine.AI.Life
{
    public enum WitnessAction
    {
        None, Orient, Watch, Cheer, MakeRoom, Flee, Hide, Report, Intervene, Rescue, Inspect, Evacuate, Replan
    }

    public enum WitnessPhase { Routine, Noticing, Responding, Assessing, Aftermath, Recovering, Replanning }

    /// <summary>Scores are percentages. Durations scale with the owner's monotonic tick rate.</summary>
    public sealed class ReactionRules
    {
        public int TicksPerSecond { get; }
        public int MildThreat { get; }
        public int PanicThreshold { get; }
        public int EvacuationThreshold { get; }
        public int CuriosityThreshold { get; }
        public int CheerThreshold { get; }
        public int RecoverySeconds { get; }

        public ReactionRules(int ticksPerSecond = 20, int mildThreat = 25, int panicThreshold = 62,
            int evacuationThreshold = 94, int curiosityThreshold = 40, int cheerThreshold = 70,
            int recoverySeconds = 6)
        {
            if (ticksPerSecond < 1 || ticksPerSecond > 10000 || mildThreat < 0 || mildThreat >= panicThreshold ||
                panicThreshold >= evacuationThreshold || evacuationThreshold > 100 || (uint)curiosityThreshold > 100 ||
                (uint)cheerThreshold > 100 || recoverySeconds < 1 || recoverySeconds > 3600)
                throw new ArgumentException("Invalid reaction rules.");
            TicksPerSecond = ticksPerSecond;
            MildThreat = mildThreat;
            PanicThreshold = panicThreshold;
            EvacuationThreshold = evacuationThreshold;
            CuriosityThreshold = curiosityThreshold;
            CheerThreshold = cheerThreshold;
            RecoverySeconds = recoverySeconds;
        }

        private static bool Able(WitnessOptions options, WitnessOptions flag) => (options & flag) != 0;

        private static WitnessAction Escape(in WitnessProfile profile, WitnessOptions options, bool evacuation)
        {
            bool cover = Able(options, WitnessOptions.HasCover), route = Able(options, WitnessOptions.HasExit);
            if (route && evacuation) return WitnessAction.Evacuate;
            if (cover && (!route || profile.Courage < 28)) return WitnessAction.Hide;
            return route ? WitnessAction.Flee : WitnessAction.Orient;
        }

        private static bool CanRescue(in WitnessProfile profile, in IncidentImpression facts, WitnessOptions options)
        {
            return facts.Seen && facts.Wounded > 0 && Able(options, WitnessOptions.AidReachable) &&
                ((profile.Role & WitnessRole.Medic) != 0 || profile.Empathy >= 75 ||
                    facts.FriendlyVictim && profile.Empathy >= 45);
        }

        internal WitnessAction Choose(in WitnessProfile profile, in IncidentImpression facts,
            WitnessOptions options, bool aftermath)
        {
            int danger = facts.Danger;
            bool evacuate = facts.Warned || !aftermath && (facts.Has(IncidentTraits.Evacuate) ||
                danger >= EvacuationThreshold && facts.Has(IncidentTraits.Hazard | IncidentTraits.Violence));
            if (evacuate) return Escape(profile, options, true);
            bool alarm = danger >= PanicThreshold;
            if (!facts.Seen)
                return alarm ? Escape(profile, options, false) : WitnessAction.Orient;
            bool responder = (profile.Role & WitnessRole.Keeper) != 0;
            bool anchored = (profile.Role & WitnessRole.OnDuty) != 0;
            if (aftermath)
            {
                if (danger >= PanicThreshold) return WitnessAction.None;
                if (CanRescue(profile, facts, options)) return WitnessAction.Rescue;
                if (Able(options, WitnessOptions.CanInspect) && (responder || facts.FriendlyVictim ||
                    !anchored && profile.Curiosity >= CuriosityThreshold) && (facts.Deaths != 0 ||
                    facts.Wounded != 0 || facts.Has(IncidentTraits.Offence | IncidentTraits.Hazard | IncidentTraits.Violence)))
                    return WitnessAction.Inspect;
                return WitnessAction.None;
            }

            bool crime = facts.Has(IncidentTraits.Offence);
            bool dangerToPeople = facts.Has(IncidentTraits.Violence | IncidentTraits.Pursuit);
            bool canFight = (profile.Role & (WitnessRole.Defender | WitnessRole.Keeper)) != 0;
            bool authorised = Able(options, WitnessOptions.CanIntervene) &&
                (facts.Evidence & IncidentEvidence.Identified) != 0;
            bool justified = responder && (crime || dangerToPeople && facts.HostileInstigator) ||
                !facts.FriendlyInstigator && (facts.FriendlyVictim || facts.HostileInstigator) && dangerToPeople;
            if (canFight && authorised && justified && profile.Courage + profile.Duty / 4 >= danger &&
                !facts.Has(IncidentTraits.Hazard) && !facts.Has(IncidentTraits.Exhibition))
                return WitnessAction.Intervene;

            if (!alarm && CanRescue(profile, facts, options) && profile.Courage >= danger)
                return WitnessAction.Rescue;
            bool report = crime && Able(options, WitnessOptions.CanReport) && !facts.FriendlyInstigator &&
                (profile.Duty >= 60 || responder || facts.FriendlyVictim) && profile.Courage >= danger / 2;
            if (report) return WitnessAction.Report;
            if (alarm || danger > MildThreat && danger + facts.Proximity / 4 > profile.Courage + 18)
                return Escape(profile, options, false);
            if (Able(options, WitnessOptions.InTheWay) && Able(options, WitnessOptions.HasExit))
                return WitnessAction.MakeRoom;
            if (facts.Has(IncidentTraits.Exhibition) && !crime && facts.Wounded == 0 && facts.Deaths == 0 &&
                !facts.Has(IncidentTraits.Hazard | IncidentTraits.Pursuit) && danger <= MildThreat &&
                !anchored && Able(options, WitnessOptions.WatchingPlace))
            {
                if (profile.Enthusiasm >= CheerThreshold && profile.Courage >= danger) return WitnessAction.Cheer;
                if (profile.Curiosity >= CuriosityThreshold) return WitnessAction.Watch;
            }
            return WitnessAction.Orient;
        }

        // Stable per person and incident. Reordering observers or changing frame cadence cannot consume another person's delay.
        private static int Vary(long person, long incident, uint salt, int count)
        {
            unchecked
            {
                ulong n = (ulong)person * 11400714819323198485UL ^ (ulong)incident * 7046029254386353131UL ^ salt;
                n ^= n >> 31;
                n *= 0x9E3779B97F4A7C15UL;
                n ^= n >> 27;
                return (int)(n % (uint)count);
            }
        }

        internal int Delay(long person, long id, in IncidentImpression facts)
        {
            int ms = 65 + (100 - facts.Proximity) * 4 + (facts.Seen ? 0 : 170) + Vary(person, id, 37, 690);
            if (facts.Warned || facts.Danger >= PanicThreshold) ms = Math.Max(65, ms / 2);
            return Math.Max(1, ms * TicksPerSecond / 1000);
        }

        internal int Dwell(long person, long id) => TicksPerSecond + Vary(person, id, 71, TicksPerSecond * 3);
        internal int Recovery(long person, long id, int danger) =>
            (int)Math.Max(1L, (35L + danger / 2 + Vary(person, id, 113, 80)) * (RecoverySeconds * TicksPerSecond) / 100);
    }
}
