using System;

namespace ZeroEngine.AI.Life
{
    public enum ApproachSource { Unknown, Observer, Other, Both }
    public enum ContactResponse { None, Glance, Brace, ProtectCargo }

    /// <summary>Physical evidence about approach, never a verdict on intent, fault, damage or payment.
    /// Observer denotes the first body. Interpret the same pair in the other order to evaluate the other person's action.</summary>
    public readonly struct ContactReading
    {
        public readonly ApproachSource Approach;
        public readonly ContactResponse Response;
        public readonly float ClosingSpeed;
        public readonly bool ConfirmedTouch;

        private ContactReading(ApproachSource source, ContactResponse response, float closing)
        {
            Approach = source;
            Response = response;
            ClosingSpeed = closing;
            ConfirmedTouch = true;
        }

        /// <summary>No one learns the approacher's identity from hearing, a warning or proximity alone.</summary>
        public ApproachSource Testimony(IncidentEvidence evidence)
        {
            const IncidentEvidence required = IncidentEvidence.Sight | IncidentEvidence.Identified;
            return (evidence & required) == required ? Approach : ApproachSource.Unknown;
        }

        public static ContactReading Read(in StreetBody observer, in StreetBody other, bool connected,
            bool carrying = false, float braceSpeed = 2.8f, float crowdThreshold = .35f)
        {
            if (!(braceSpeed > 0) || !float.IsFinite(braceSpeed) ||
                !(crowdThreshold >= 0 && crowdThreshold < braceSpeed))
                throw new ArgumentOutOfRangeException(nameof(braceSpeed));
            if (!connected) return default;
            var pair = StreetEncounter.Predict(observer, other, 1);
            if (pair.Response != EncounterResponse.Contact) return default;
            double x = (double)other.X - observer.X, z = (double)other.Z - observer.Z;
            double distance = Math.Sqrt(x * x + z * z);
            var source = ApproachSource.Unknown;
            if (distance > .001 && pair.ClosingSpeed > crowdThreshold)
            {
                double a = (x * observer.VelocityX + z * observer.VelocityZ) / distance;
                double b = -(x * other.VelocityX + z * other.VelocityZ) / distance;
                if (a > crowdThreshold && b > crowdThreshold) source = ApproachSource.Both;
                else if (a > crowdThreshold) source = ApproachSource.Observer;
                else if (b > crowdThreshold) source = ApproachSource.Other;
            }
            var response = pair.ClosingSpeed < braceSpeed ? ContactResponse.Glance :
                carrying ? ContactResponse.ProtectCargo : ContactResponse.Brace;
            return new ContactReading(source, response, pair.ClosingSpeed);
        }
    }
}
