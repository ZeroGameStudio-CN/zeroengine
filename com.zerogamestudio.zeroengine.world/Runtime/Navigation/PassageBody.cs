using System;

namespace ZeroEngine.World.Navigation
{
    public readonly struct PassageKnot
    {
        public readonly float X,Z,ShoulderDegrees;
        public PassageKnot(float x,float z,float shoulderDegrees)
        {
            if(!(Math.Abs(x)<=1000000 && Math.Abs(z)<=1000000 && Math.Abs(shoulderDegrees)<=3600))
                throw new ArgumentException("Invalid passage pose.");
            X=x;Z=z;ShoulderDegrees=shoulderDegrees;
        }
        public static PassageKnot Between(in PassageKnot a,in PassageKnot b,float t)
        {
            if(!(t>=0 && t<=1))throw new ArgumentOutOfRangeException(nameof(t));
            return new PassageKnot(a.X+(b.X-a.X)*t,a.Z+(b.Z-a.Z)*t,
                a.ShoulderDegrees+(b.ShoulderDegrees-a.ShoulderDegrees)*t);
        }
    }

    public delegate bool CapsuleClear(float x0,float z0,float x1,float z1,float radius,float height);

    /// <summary>Optional, authored passage through a small verified space. The controller must be
    /// capable of the pose, hold the passage and be free of cargo. Never adjust an actor's
    /// collision bounds in response to a failed query. Standing and carrying use separate profiles.</summary>
    public readonly struct PassageBody
    {
        public readonly float Height,Radius,ShoulderOffset,MaxSpeed,TurnPerSecond;
        public PassageBody(float height,float radius,float offset,float maxSpeed,float turnPerSecond)
        {
            if(!(height>0 && height<=100 && radius>0 && 2*radius<=height && offset>=0 && offset<=radius &&
                 maxSpeed>0 && maxSpeed<=100 && turnPerSecond>0 && turnPerSecond<=720))
                throw new ArgumentException("Invalid passage body.");
            Height=height;Radius=radius;ShoulderOffset=offset;MaxSpeed=maxSpeed;TurnPerSecond=turnPerSecond;
        }

        public int Ticks(in PassageKnot from,in PassageKnot to,float requestedSpeed,int ticksPerSecond)
        {
            if(!(requestedSpeed>0 && requestedSpeed<=100) || ticksPerSecond<1 || ticksPerSecond>1000 || MaxSpeed<=0)
                throw new ArgumentOutOfRangeException(nameof(requestedSpeed));
            double dx=from.X-to.X,dz=from.Z-to.Z;
            double walk=Math.Sqrt(dx*dx+dz*dz)/Math.Min(requestedSpeed,MaxSpeed);
            double turn=Math.Abs(from.ShoulderDegrees-to.ShoulderDegrees)/TurnPerSecond;
            return Math.Max(1,checked((int)Math.Ceiling(Math.Max(walk,turn)*ticksPerSecond)));
        }

        public bool Sweep(in PassageKnot from,in PassageKnot to,bool clearHands,bool hasAccess,CapsuleClear clear)
        {
            if(clear==null || !clearHands || !hasAccess || Radius<=0)return false;
            double dx=from.X-to.X,dz=from.Z-to.Z;
            double degrees=Math.Abs(to.ShoulderDegrees-from.ShoulderDegrees);
            if(degrees>180 || dx*dx+dz*dz>4096)return false;
            int n=(int)Math.Max(1,Math.Ceiling(Math.Max(Math.Sqrt(dx*dx+dz*dz)/.24,degrees/5)));
            // A rotational arc deviates slightly from its chord. Expand the sweep by that exact bound.
            float r=Radius+(float)(ShoulderOffset*(1-Math.Cos(degrees*Math.PI/(360*n))));
            var a=from;
            for(int k=1;k<=n;k++)
            {
                var b=PassageKnot.Between(from,to,k/(float)n);
                if(!clear(a.X,a.Z,b.X,b.Z,r,Height))return false;
                if(ShoulderOffset>0)
                {
                    double ra=a.ShoulderDegrees*Math.PI/180,rb=b.ShoulderDegrees*Math.PI/180;
                    float ax=ShoulderOffset*(float)Math.Cos(ra),az=ShoulderOffset*(float)Math.Sin(ra);
                    float bx=ShoulderOffset*(float)Math.Cos(rb),bz=ShoulderOffset*(float)Math.Sin(rb);
                    if(!clear(a.X-ax,a.Z-az,b.X-bx,b.Z-bz,r,Height) ||
                       !clear(a.X+ax,a.Z+az,b.X+bx,b.Z+bz,r,Height))return false;
                }
                a=b;
            }
            return true;
        }
    }
}
