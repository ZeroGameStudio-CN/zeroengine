using System;

namespace ZeroEngine.AI.Life
{
    /// <summary>Observation on one traversable surface. Body contact and social clearance are distinct.</summary>
    public readonly struct StreetBody
    {
        public readonly float X, Z, VelocityX, VelocityZ;
        public readonly float Radius, Clearance;
        public readonly int Surface;
        public readonly bool Holding;

        public StreetBody(float x, float z, float velocityX, float velocityZ, float radius,
            float clearance, int surface = 0, bool holding = false)
        {
            if (!float.IsFinite(x) || !float.IsFinite(z) ||
                !float.IsFinite(velocityX) || !float.IsFinite(velocityZ) ||
                !float.IsFinite(radius) || !float.IsFinite(clearance) ||
                radius <= 0 || clearance < radius) throw new ArgumentOutOfRangeException(nameof(radius));
            X = x;
            Z = z;
            VelocityX = velocityX;
            VelocityZ = velocityZ;
            Radius = radius;
            Clearance = clearance;
            Surface = surface;
            Holding = holding;
        }
    }

    public enum EncounterResponse { KeepCourse, Ease, Yield, Hold, Contact }

    /// <summary>Describes one pair only. Never infer damage, guilt or a financial event from proximity.</summary>
    public readonly struct StreetEncounter
    {
        public readonly EncounterResponse Response;
        public readonly float ClosestIn;
        public readonly float ClosingSpeed;
        public readonly float Risk;

        private StreetEncounter(EncounterResponse response, double time, double closingSpeed, double risk)
        {
            Response = response;
            ClosestIn = (float)time;
            ClosingSpeed = (float)closingSpeed;
            Risk = (float)risk;
        }

        public static StreetEncounter Predict(in StreetBody self, in StreetBody other, float horizon,
            bool visible = true, bool hasPriority = false)
        {
            if (self.Radius <= 0 || other.Radius <= 0 || !float.IsFinite(horizon) || horizon <= 0)
                throw new ArgumentOutOfRangeException(nameof(horizon));
            if (self.Surface != other.Surface) return default;
            double x = (double)other.X - self.X, z = (double)other.Z - self.Z;
            double vx = (double)other.VelocityX - self.VelocityX, vz = (double)other.VelocityZ - self.VelocityZ;
            double dist2 = x * x + z * z;
            double dot = x * vx + z * vz;
            double hard = (double)self.Radius + other.Radius;
            double closing = Math.Max(0, -dot / Math.Sqrt(Math.Max(.000001, dist2)));
            if (dist2 < hard * hard)
                return new StreetEncounter(EncounterResponse.Contact, 0, closing, 1);
            if (!visible || dot >= 0) return default;
            double speed2 = vx * vx + vz * vz;
            if (speed2 < .000001) return default;
            double time = Math.Min(horizon, -dot / speed2);
            double dx = x + time * vx, dz = z + time * vz;
            double distance = Math.Sqrt(dx * dx + dz * dz);
            double soft = (double)self.Clearance + other.Clearance;
            if (distance >= soft) return default;
            double risk = (1 - distance / soft) * (1 - .5 * time / horizon);
            var reaction = self.Holding || hasPriority ? EncounterResponse.Hold :
                distance >= hard ? EncounterResponse.Ease : EncounterResponse.Yield;
            return new StreetEncounter(reaction, time, closing, risk);
        }
    }
}
