using System;

namespace ZeroEngine.AI.Life
{
    [Flags]
    public enum WitnessRole
    {
        Civilian = 0, Keeper = 1, Defender = 2, Medic = 4, OnDuty = 8
    }

    /// <summary>Stable traits in [0,100]. Faction zero denotes unknown or unaffiliated.</summary>
    public readonly struct WitnessProfile
    {
        public readonly long Id;
        public readonly int Faction, Courage, Curiosity, Empathy, Duty, Enthusiasm;
        public readonly WitnessRole Role;
        public readonly float Sight, Hearing, HalfAngleCos;

        public WitnessProfile(long id, WitnessRole role, int faction, int courage, int curiosity, int empathy,
            int duty, int enthusiasm, float sight, float hearing, float halfAngleCos = 0)
        {
            const WitnessRole valid = WitnessRole.Keeper | WitnessRole.Defender | WitnessRole.Medic | WitnessRole.OnDuty;
            if (id <= 0 || faction < 0 || (role & ~valid) != 0 || (uint)courage > 100 ||
                (uint)curiosity > 100 || (uint)empathy > 100 || (uint)duty > 100 || (uint)enthusiasm > 100 ||
                !IncidentPoint.Finite(sight) || !IncidentPoint.Finite(hearing) || sight < 0 || hearing < 0 ||
                !(halfAngleCos >= -1 && halfAngleCos <= 1))
                throw new ArgumentException("Invalid witness profile.");
            Id = id;
            Faction = faction;
            Courage = courage;
            Curiosity = curiosity;
            Empathy = empathy;
            Duty = duty;
            Enthusiasm = enthusiasm;
            Role = role;
            Sight = sight;
            Hearing = hearing;
            HalfAngleCos = halfAngleCos;
        }
    }

    /// <summary>The host supplies position, facing and ownership at the current simulation tick.
    /// MayInterrupt is false during uninterruptible work or another controller's lease.</summary>
    public readonly struct WitnessView
    {
        public readonly int Region;
        public readonly IncidentPoint Position, Facing;
        public readonly bool MayInterrupt, MayResume;

        public WitnessView(int region, IncidentPoint position, IncidentPoint facing,
            bool mayInterrupt = true, bool mayResume = true)
        {
            if (region < 0) throw new ArgumentOutOfRangeException(nameof(region));
            Region = region;
            Position = position;
            Facing = facing;
            MayInterrupt = mayInterrupt;
            MayResume = mayResume;
        }
    }

    /// <summary>Facts from visibility, authority, relationship and path queries for this witness and event.
    /// An offer alone neither reserves a resource nor permits a business transaction.</summary>
    [Flags]
    public enum WitnessOptions
    {
        None = 0, HasExit = 1, HasCover = 2, WatchingPlace = 4, InTheWay = 8, CanReport = 16,
        CanIntervene = 32, AidReachable = 64, CanInspect = 128, EvacuationWarning = 256,
        RecognisesPeople = 512, HostileInstigator = 1024, FriendlyVictim = 2048
    }

    public readonly struct WitnessConditions
    {
        public readonly int LightTransmission, SoundTransmission;
        public readonly WitnessOptions Options;
        public WitnessConditions(int lightTransmission, int soundTransmission, WitnessOptions options)
        {
            if ((uint)lightTransmission > 100 || (uint)soundTransmission > 100 || (uint)options > 4095)
                throw new ArgumentException("Invalid observation.");
            LightTransmission = lightTransmission;
            SoundTransmission = soundTransmission;
            Options = options;
        }
    }

    public interface IIncidentConditions
    {
        WitnessConditions Read(in WitnessProfile witness, in WitnessView view, WorldIncident incident);
    }

    [Flags]
    public enum IncidentEvidence { None = 0, Sound = 1, Sight = 2, Warning = 4, Identified = 8 }

    /// <summary>Only the evidence available to one observer. A location-free public warning
    /// cannot disclose the cause, identities or casualties.</summary>
    public readonly struct IncidentImpression
    {
        public readonly IncidentEvidence Evidence;
        public readonly int Proximity, Danger, Wounded, Deaths;
        public readonly bool FriendlyVictim, HostileInstigator, FriendlyInstigator;
        public readonly IncidentTraits Traits;
        public readonly long Patient;

        internal IncidentImpression(IncidentEvidence evidence, int proximity, int danger,
            int wounded, int deaths, bool friendlyVictim, bool hostileInstigator, bool friendlyInstigator,
            IncidentTraits traits, long patient)
        {
            Evidence = evidence;
            Proximity = proximity;
            Danger = danger;
            Wounded = wounded;
            Deaths = deaths;
            FriendlyVictim = friendlyVictim;
            HostileInstigator = hostileInstigator;
            FriendlyInstigator = friendlyInstigator;
            Traits = traits;
            Patient = patient;
        }

        public bool Seen => (Evidence & IncidentEvidence.Sight) != 0;
        public bool Warned => (Evidence & IncidentEvidence.Warning) != 0;
        public bool Has(IncidentTraits flags) => (Traits & flags) != 0;
    }

    public static class IncidentSenses
    {
        private static bool InFront(in WitnessProfile profile, in WitnessView view, IncidentPoint at, double distance)
        {
            if (distance <= .001 || profile.HalfAngleCos == -1) return true;
            var f = view.Facing;
            double length = Math.Sqrt(f.SquareDistance(default));
            if (length < .00001) return false;
            var p = view.Position;
            double dot = f.X * ((double)at.X - p.X) + f.Y * ((double)at.Y - p.Y) + f.Z * ((double)at.Z - p.Z);
            return dot >= profile.HalfAngleCos * length * distance;
        }

        /// <summary>Attention and confidentiality are evaluated separately. Never grant identity via noise.</summary>
        public static IncidentImpression Perceive(in WitnessProfile profile, in WitnessView view,
            WorldIncident item, in WitnessConditions conditions)
        {
            if (item == null) throw new ArgumentNullException(nameof(item));
            if (profile.Id <= 0) throw new ArgumentException("Invalid witness.");
            if (item.Region != view.Region || item.Phase == IncidentPhase.Withdrawn || item.Involves(profile.Id))
                return default;
            var options = conditions.Options;
            double distance = Math.Sqrt(view.Position.SquareDistance(item.Position));
            double visual = Math.Min(item.Range, profile.Sight) * (conditions.LightTransmission / 100d);
            double sound = Math.Min(item.SoundRange, profile.Hearing) * (conditions.SoundTransmission / 100d);
            bool seen = visual > 0 && distance <= visual && InFront(profile, view, item.Position, distance);
            bool heard = sound > 0 && distance <= sound;
            bool warning = !item.Closed && (options & WitnessOptions.EvacuationWarning) != 0 && distance <= item.Range;
            if (!seen && !heard && !warning) return default;
            bool identified = seen && (options & WitnessOptions.RecognisesPeople) != 0;
            IncidentEvidence evidence = (heard ? IncidentEvidence.Sound : 0) | (seen ? IncidentEvidence.Sight : 0) |
                (warning ? IncidentEvidence.Warning : 0) | (identified ? IncidentEvidence.Identified : 0);
            int proximity = (int)(100 * Math.Max(0, 1 - distance / item.Range));
            // Sound conveys urgency, not whether there was violence, a crime or a death.
            int danger = seen ? item.Threat : heard ? (int)(item.Threat * (1 - .45 * distance / sound)) : 0;
            if (seen && !item.Closed && item.Deaths > 0) danger = Math.Max(danger, 88);
            if (warning) danger = Math.Max(danger, 95);
            bool friend = false, opponent = false, culprit = false;
            long patient = 0;
            if (identified)
            {
                friend = (options & WitnessOptions.FriendlyVictim) != 0;
                opponent = (options & WitnessOptions.HostileInstigator) != 0;
                bool aidingAlly = false;
                for (int i = 0; i < item.ParticipantCount; ++i)
                {
                    var person = item.ParticipantAt(i);
                    bool ally = profile.Faction != 0 && person.Faction == profile.Faction;
                    if (person.Instigator && ally) culprit = true;
                    if (!person.Instigator && ally) friend = true;
                    if (person.Injury != IncidentInjury.Wounded || patient != 0 && (!ally || aidingAlly)) continue;
                    patient = person.Id;
                    aidingAlly = ally;
                }
            }
            return new IncidentImpression(evidence, proximity, danger, seen ? item.Wounded : 0, seen ? item.Deaths : 0,
                friend, opponent, culprit, seen ? item.Traits : IncidentTraits.None, patient);
        }
    }
}
