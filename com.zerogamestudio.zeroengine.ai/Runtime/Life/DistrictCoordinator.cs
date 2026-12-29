using System;
using System.Collections.Generic;

namespace ZeroEngine.AI.Life
{
    public enum DistrictMeasure { None, OpenCover, OrderGoods, Hire, ExtendService, FoodRelief, Redirect, SuspendTrade }
    public enum MeasureResult { Selected, Unnecessary, RiskTooHigh, Unavailable, Expensive, Forbidden }

    public readonly struct DistrictLoss
    {
        public readonly int Shortage,Poverty,QueueDelay,Exposed,MissedWork,Trapped;
        public DistrictLoss(int shortfall,int poverty,int waiting,int exposed,int missed,int trapped)
        {
            if((uint)shortfall>1000 || (uint)poverty>1000 || (uint)waiting>1000 || (uint)exposed>1000 ||
               (uint)missed>1000 || (uint)trapped>1000)throw new ArgumentException("Unnormalized pressure.");
            Shortage=shortfall;Poverty=poverty;QueueDelay=waiting;Exposed=exposed;MissedWork=missed;Trapped=trapped;
        }
        internal long Score=>8L*Shortage+7L*Poverty+2L*QueueDelay+4L*Exposed+3L*MissedWork+25L*Trapped;
    }

    public readonly struct DistrictOption
    {
        public readonly DistrictMeasure Action;
        public readonly int Cost,Units,Capacity;
        public readonly bool Authorized,Safe,Reachable;
        public readonly DistrictLoss Next,Later;
        public DistrictOption(DistrictMeasure action,int cost,int units,int capacity,bool authorized,bool safe,
            bool reachable,in DistrictLoss next,in DistrictLoss later)
        {
            if((uint)action>(uint)DistrictMeasure.SuspendTrade || cost<0 || units<0 || capacity<0)
                throw new ArgumentException("Invalid district offer.");
            Action=action;Cost=cost;Units=units;Capacity=capacity;
            Authorized=authorized;Safe=safe;Reachable=reachable;Next=next;Later=later;
        }
    }

    /// <summary>Compare authorized first steps with continuing the present course.
    /// No writes to health, mortality, inventory, funds, traffic permissions or story control.</summary>
    public static class DistrictCoordinator
    {
        public static MeasureResult Review(in DistrictOption option,int budget)
        {
            if(!option.Authorized || option.Action==DistrictMeasure.None)return MeasureResult.Forbidden;
            if(!option.Safe)return MeasureResult.RiskTooHigh;
            if(option.Cost>budget)return MeasureResult.Expensive;
            if(!option.Reachable || option.Units<=0 || option.Units>option.Capacity)return MeasureResult.Unavailable;
            return MeasureResult.Selected;
        }
        public static DistrictMeasure Plan(in DistrictLoss next,in DistrictLoss later,
            IReadOnlyList<DistrictOption> options,int remaining,int reserved,DistrictMeasure previous)
        {
            if(options==null || options.Count>64 || remaining<0 || reserved<0)
                throw new ArgumentException("Invalid director forecast.");
            int budget=Math.Max(0,remaining-reserved);
            long best=next.Score*10+later.Score*8;
            DistrictMeasure chosen=DistrictMeasure.None;
            for(int i=0;i<options.Count;i++)
            {
                var x=options[i];
                if(Review(x,budget)!=MeasureResult.Selected)continue;
                if(x.Next.Trapped>next.Trapped || x.Later.Trapped>later.Trapped)continue;
                long score=10*x.Next.Score+8*x.Later.Score+(x.Action==previous?0:1200)
                           + 2000L*x.Cost/Math.Max(1,budget);
                if(score<best || score==best && (int)x.Action<(int)chosen)
                {
                    best=score;chosen=x.Action;
                }
            }
            return chosen;
        }
    }

    [Serializable]
    public struct EffectRecord
    {
        public long Cause,Parent,Number,Subject;
        public int Kind,Depth;
    }

    public enum EffectStatus { Accepted, Duplicate, Deferred, TooDeep, Full, Invalid }
    /// <summary>One short-lived causal window. Parent references must already be committed.
    /// Repeated presentation and quotes cannot manufacture another request for the same effect.</summary>
    public sealed class EffectWindow
    {
        private readonly long _cause;
        private readonly int _depth,_limit;
        private readonly List<EffectRecord> _effects=new List<EffectRecord>();
        private readonly Dictionary<(long,int),int> _seen=new Dictionary<(long,int),int>();
        private int _remaining;
        public int Count=>_effects.Count;
        public int Deferred { get; private set; }
        public EffectWindow(long cause,int depth,int limit,int budget)
        {
            if(cause<1 || depth<1 || depth>64 || limit<1 || limit>1000000)
                throw new ArgumentException("Invalid causal limits.");
            _cause=cause;_depth=depth;_limit=limit;OpenSlice(budget);
        }
        public void OpenSlice(int budget)
        {
            if(budget<1 || budget>_limit)throw new ArgumentOutOfRangeException(nameof(budget));
            _remaining=budget;
        }
        public EffectStatus TryRecord(long subject,int kind,long parent,out EffectRecord result)
        {
            result=default;
            if(subject<1 || kind<1 || parent<0 || parent>Count)return EffectStatus.Invalid;
            if(_seen.TryGetValue((subject,kind),out int index)){result=_effects[index];return EffectStatus.Duplicate;}
            int level=parent==0?1:_effects[(int)parent-1].Depth+1;
            if(level>_depth)return EffectStatus.TooDeep;
            if(Count==_limit)return EffectStatus.Full;
            if(_remaining==0){Deferred++;return EffectStatus.Deferred;}
            result=new EffectRecord{Number=Count+1,Cause=_cause,Subject=subject,Kind=kind,Parent=parent,Depth=level};
            _remaining--;
            _seen.Add((subject,kind),Count);
            _effects.Add(result);
            return EffectStatus.Accepted;
        }
        public EffectRecord[] Capture()=>_effects.ToArray();
        public static EffectWindow Restore(long cause,int depth,int limit,int budget,EffectRecord[] rows)
        {
            if(rows==null || rows.Length>limit)throw new ArgumentException("Missing effect log.");
            var w=new EffectWindow(cause,depth,limit,limit);
            foreach(var row in rows)
                if(w.TryRecord(row.Subject,row.Kind,row.Parent,out var actual)!=EffectStatus.Accepted ||
                   !actual.Equals(row))throw new ArgumentException("Inconsistent effect chain.");
            w.OpenSlice(budget);
            return w;
        }
    }
}
