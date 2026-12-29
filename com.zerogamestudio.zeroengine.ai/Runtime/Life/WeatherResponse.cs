using System;

namespace ZeroEngine.AI.Life
{
    public static class WeatherResponse
    {
        // Exact integration of dw/dt = a*(1-w) - b*w over an interval with fixed effective exposure.
        public static double Moisture(double initial,int exposure,long minutes)
        {
            if(!(initial>=0 && initial<=1) || (uint)exposure>1000 || minutes<0)
                throw new ArgumentOutOfRangeException(nameof(exposure));
            if(minutes==0)return initial;
            double inlet=.085*exposure*.001, drying=.022*(1000-exposure)*.001;
            double rate=inlet+drying;
            if(rate==0)return initial;
            double steady=inlet/rate;
            return steady+(initial-steady)*Math.Exp(-rate*minutes);
        }

        private static int Integrate(int x,int slope,long minutes)=>
            Math.Max(0,Math.Min(1000,x+slope*(int)Math.Min(1000,minutes)));

        private static bool CanOpen(in RegionalConditions c,in LocalExposure x)=>
            x.OwnsShield && x.ShieldUsable && x.Protection>0 && x.WorkingHands<2 && !x.Indoors &&
            c.Wind<700 && !c.Evacuate;

        private static WeatherAction Choose(in RegionalConditions c,in LocalExposure x,double wet,
            WeatherAction previous,bool emergency,out bool seeks)
        {
            seeks=false;
            if(x.StoryControl || x.OnVessel)return WeatherAction.Continue;
            if(emergency)return WeatherAction.YieldToEmergency;
            if(c.Evacuate && x.AtRisk)return WeatherAction.Evacuate;
            bool safe=CanOpen(c,x);
            if(x.ShieldOpen && (!safe || c.Precipitation<105))return WeatherAction.CloseShield;
            bool mayGo=x.CanLeave && !x.ReservedDuty && x.RouteOpen;
            if(c.Wind>=850 && !x.Indoors)
                return mayGo && x.ShelterOpen?WeatherAction.SeekCover:WeatherAction.SlowDown;
            if((c.Curfew || c.OutdoorClosed) && x.CanDelay)return WeatherAction.WaitIndoors;
            if(c.Smoke>220 || c.Haze>=540)
                return x.HasMask && x.WorkingHands<2 ? WeatherAction.Mask:WeatherAction.SlowDown;
            if(x.Indoors)
                return x.CanDelay && c.Precipitation>=650?WeatherAction.WaitIndoors:WeatherAction.Continue;
            if(!x.RouteOpen && !x.ReservedDuty)return WeatherAction.ChangeRoute;
            if(c.Cold>=650 && x.HasHeat && mayGo)return WeatherAction.WarmUp;
            if(c.Heat>=680)
            {
                if(x.HasWater && x.WorkingHands<2)return WeatherAction.Drink;
                if(mayGo && x.ShelterOpen && x.Cover<650)return WeatherAction.SeekShade;
            }
            if(x.Cover>=850 && c.Precipitation>=180)
                return x.ShieldOpen?WeatherAction.CloseShield:WeatherAction.StaySheltered;
            if(x.ShieldOpen)return WeatherAction.Continue;
            int exposure=x.RainExposure(c);
            int threshold=(previous==WeatherAction.SeekCover || previous==WeatherAction.SeekSeller ||
                previous==WeatherAction.GuardCargo?90:180)+x.Resolve;
            if(exposure<threshold)return c.Snow>=450?WeatherAction.SlowDown:WeatherAction.Continue;
            if(safe)return WeatherAction.OpenShield;
            int risk=exposure+3*x.CargoRisk+(int)(wet*200);
            // All terms use the same comfort scale. Impossible actions never enter the comparison.
            int best=0;
            WeatherAction action=WeatherAction.Continue;
            if(x.WorkingHands==2)
            {
                best=risk/3;action=WeatherAction.GuardCargo;
            }
            if(mayGo && x.ShelterOpen)
            {
                int value=risk-9*x.WalkMinutes-7*x.WaitingMinutes-4*x.DelayCost+
                    (previous==WeatherAction.SeekCover?75:0);
                if(value>best){best=value;action=WeatherAction.SeekCover;}
            }
            if(mayGo && c.TradePermitted && !x.OwnsShield && x.WorkingHands<2 &&
                x.CanBuy && x.Limit>0 && x.Spendable>0)
            {
                int ceiling=Math.Min(x.Limit,x.Spendable);
                seeks=x.Quote==0 || x.Quote<=ceiling;
                if(seeks)
                {
                    int value=risk+3*x.DelayCost+x.Curiosity-10*x.WalkMinutes-5*x.WaitingMinutes-
                        (int)(180L*x.Quote/ceiling)+(previous==WeatherAction.SeekSeller?75:0);
                    if(value>best)action=WeatherAction.SeekSeller;
                }
            }
            if(action==WeatherAction.Continue && x.CanDelay && !x.ReservedDuty && risk>700)
                action=WeatherAction.WaitIndoors;
            return action;
        }

        public static WeatherDecision Update(ref WeatherMemory m,long seed,long minute,
            in RegionalConditions region,in LocalExposure local,bool emergency=false)
        {
            m.Validate();
            if(!region.Valid() || !local.Valid() || minute<m.Last || minute>=long.MaxValue-1440 || minute<region.Since)
                throw new ArgumentException("Invalid local weather sample.");
            long dt=minute-m.Last;
            m.Cold=Integrate(m.Cold,m.ColdRate,dt);
            m.Heat=Integrate(m.Heat,m.HeatRate,dt);
            m.Last=minute;
            int exposure=local.RainExposure(region);
            if(exposure!=m.Exposure)
            {
                // Rebase only at a physical edge. Extra camera reads cannot accumulate round-off.
                m.MoistureBits=BitConverter.DoubleToInt64Bits(m.Wetness);
                m.Since=minute;
                m.Exposure=exposure;
            }
            m.ColdRate=local.HasHeat || local.Indoors?-10:region.Cold/40-7;
            m.HeatRate=local.Indoors?-8:region.Heat*(1000-local.Cover)/40000-7;
            var proposed=Choose(region,local,m.Wetness,m.Action,emergency,out var demand);
            bool forced=m.Action==WeatherAction.OpenShield && local.ShieldOpen ||
                m.Action==WeatherAction.CloseShield && !local.ShieldOpen ||
                local.OnVessel || local.StoryControl || emergency || region.Hazardous ||
                local.ShieldOpen && !CanOpen(region,local) || m.Action==WeatherAction.SeekCover && !local.ShelterOpen ||
                m.Action==WeatherAction.OpenShield && !CanOpen(region,local) ||
                m.Action==WeatherAction.SeekSeller && !demand || m.Action==WeatherAction.StaySheltered && local.Cover<850 ||
                !local.RouteOpen || m.Action==WeatherAction.Evacuate || m.Action==WeatherAction.YieldToEmergency;
            if(m.Cause!=region.Cause || m.Pending!=proposed)
            {
                m.Pending=proposed;m.Cause=region.Cause;
                uint lane=260u+(uint)proposed;
                long delay=1+(long)(LifeMath.Sample(seed,m.Person,m.Cause,lane)%4);
                m.Review=minute+delay;
            }
            if(m.Action!=proposed && (forced || minute>=Math.Max(m.Review,m.HoldUntil)))
            {
                m.Action=proposed;
                m.HoldUntil=minute+2;
            }
            int speed=Math.Max(35,100-region.Snow/35-region.Wind/50-region.Haze/70);
            if(local.Indoors || local.OnVessel || local.StoryControl)speed=100;
            return new WeatherDecision(m.Action,m.Action==proposed?minute+5:Math.Max(m.HoldUntil,m.Review),
                demand && m.Action==WeatherAction.SeekSeller,speed,m.Wetness);
        }
    }
}
