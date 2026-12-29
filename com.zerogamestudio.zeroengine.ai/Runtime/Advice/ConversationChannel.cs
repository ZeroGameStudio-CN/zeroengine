using System;

namespace ZeroEngine.AI.Advice
{
    public enum StartStatus { Requested, Local, Busy, Replayed, Conflict, Expired, Unavailable }

    /// <summary>One channel per player. Begin, Poll and Cancel are owned by the world thread.
    /// A provider callback may only fill its own mailbox. No waiting or gameplay callbacks in the source.</summary>
    public sealed class ConversationChannel : IDisposable
    {
        private sealed class Pending
        {
            internal readonly ConversationTurn Turn;
            internal readonly IExpressionSource Source;
            internal readonly long Epoch;
            internal readonly int Cap;
            internal readonly AdviceChannel Route;
            private readonly object _gate=new object();
            private bool _has;
            private ExpressionResult _value;
            internal Pending(ConversationTurn turn,IExpressionSource source,AdviceChannel route,long epoch,int cap)
            { Turn=turn;Source=source;Epoch=epoch;Cap=cap;Route=route; }
            internal void Receive(ExpressionResult value)
            {
                if(value.Request!=Turn.Id)return;
                lock(_gate){if(!_has){_value=value;_has=true;}}
            }
            internal bool TryRead(out ExpressionResult result)
            {
                lock(_gate){result=_value;return _has;}
            }
        }

        private readonly long _session;
        private readonly IUsagePort _usage;
        private readonly IExpressionSource _official,_personal;
        private readonly IExpressionReview _review;
        private Pending _pending;
        private ConversationTurn _last;
        private bool _disposed;
        private long _time;
        public bool Active=>_pending!=null;
        public ResponseLine Current { get; private set; }

        public ConversationChannel(long session,IUsagePort usage,IExpressionSource official,
            IExpressionSource personal,IExpressionReview review)
        {
            if(session<1 || official!=null && official.Channel!=AdviceChannel.Official ||
                personal!=null && personal.Channel!=AdviceChannel.Personal)
                throw new ArgumentException("Incorrect provider binding.");
            _session=session;_usage=usage;_official=official;_personal=personal;_review=review;
        }

        private static DeliveryState Attempt(Func<DeliveryState> operation)
        {
            try{return operation();}
            catch(Exception){return DeliveryState.Unknown;}
        }

        private bool Time(long now)
        {
            if(_disposed || now<_time)return false;
            _time=now;
            return true;
        }

        private void Local(DeliveryState state=DeliveryState.None)
        {
            Current=new ResponseLine(AdviceChannel.Local,_last.Original,state);
        }

        public StartStatus Begin(ConversationTurn turn,AdviceAccess permissions,long now)
        {
            if(turn==null || turn.Session!=_session || !Time(now))return StartStatus.Conflict;
            if(_last!=null && (turn.Sequence<=_last.Sequence || turn.Id==_last.Id))
                return _last.Same(turn)?StartStatus.Replayed:StartStatus.Conflict;
            if(Active)return StartStatus.Busy;
            _last=turn;
            Local();
            if(now>=turn.Expires)return StartStatus.Expired;
            if(permissions.SwitchSequence!=turn.Sequence)permissions.SwitchOnce=false;
            var channel=permissions.Choose(turn.Points);
            if(channel==AdviceChannel.Local)return StartStatus.Local;
            var source=channel==AdviceChannel.Official?_official:_personal;
            if(source==null || _review==null || channel==AdviceChannel.Official && _usage==null)
                return StartStatus.Unavailable;
            if(channel==AdviceChannel.Official)
            {
                var status=Attempt(()=>_usage.Reserve(turn));
                Local(status);
                if(status!=DeliveryState.Reserved)return StartStatus.Unavailable;
            }
            int cap=channel==AdviceChannel.Official?turn.Points:permissions.PersonalCeiling;
            var pending=new Pending(turn,source,channel,permissions.PermissionEpoch,cap);
            _pending=pending;
            try{source.Request(turn.Id,turn.Context,turn.Expires,cap,pending.Receive);}
            catch(Exception)
            {
                _pending=null;
                Local(DeliveryState.Unknown);
                return StartStatus.Unavailable;
            }
            return StartStatus.Requested;
        }

        public ResponseLine Poll(long now,long person,long revision,AdviceAccess permissions)
        {
            var item=_pending;
            if(item==null)return Current;
            var turn=item.Turn;
            if(permissions.SwitchSequence!=turn.Sequence)permissions.SwitchOnce=false;
            if(!Time(now) || now>=turn.Expires || person!=turn.Person || revision!=turn.Revision ||
               !permissions.StillPermits(item.Route,item.Epoch,item.Cap))
            {
                Cancel();
                return Current;
            }
            if(!item.TryRead(out var result))return Current;
            _pending=null;
            if(result.Uncertain)
            {
                Local(DeliveryState.Unknown);
                return Current;
            }
            bool valid=false;
            try
            {
                valid=DialogueContext.Plain(result.Expression,240) &&
                    _review.Accept(turn.Context,result.Expression);
            }
            catch(Exception){valid=false;}
            var state=DeliveryState.None;
            if(item.Route==AdviceChannel.Official)
            {
                state=valid?Attempt(()=>_usage.Deliver(turn,result.Expression)):Attempt(()=>_usage.Release(turn));
                valid&=state==DeliveryState.Confirmed;
            }
            if(!valid)Local(state);
            else Current=new ResponseLine(item.Route,result.Expression,state);
            return Current;
        }

        public void Cancel()
        {
            var pending=_pending;
            if(pending==null)return;
            _pending=null;
            try{pending.Source.Cancel(pending.Turn.Id);}
            catch(Exception){ /* The service receipt is authoritative even after transport cancellation. */ }
            Local(pending.Route==AdviceChannel.Official?Attempt(()=>_usage.Release(pending.Turn)):DeliveryState.None);
        }

        public DeliveryState Inspect(ConversationTurn turn)=>
            _usage==null || turn==null || turn.Session!=_session?DeliveryState.None:Attempt(()=>_usage.Inspect(turn));

        public void Dispose()
        {
            Cancel();
            _disposed=true;
        }
    }

    public readonly struct DistrictSuggestion
    {
        public readonly int Option,Priority,Reason;
        public DistrictSuggestion(int option,int priority,int reason)
        {Option=option;Priority=priority;Reason=reason;}
    }

    // Dedicated operator port. It intentionally has no access to the player channel, dialogue or usage port.
    public interface IDistrictAdvisor
    {
        bool TryRank(int district,int[] deficits,int[] allowedOptions,int operatingLimit,out DistrictSuggestion answer);
    }

    public static class AdvisoryBoard
    {
        public static bool Suggest(IDistrictAdvisor source,bool enabled,int district,int[] deficits,
            int[] allowedOptions,int operatingLimit,out DistrictSuggestion advice)
        {
            advice=default;
            if(!enabled || source==null || operatingLimit<1 || district<1 || deficits==null || deficits.Length>16 ||
               allowedOptions==null || allowedOptions.Length<1 || allowedOptions.Length>64)return false;
            foreach(int n in deficits)if((uint)n>1000)return false;
            try
            {
                if(!source.TryRank(district,(int[])deficits.Clone(),(int[])allowedOptions.Clone(),
                    operatingLimit,out var result) || result.Option<=0 || Array.IndexOf(allowedOptions,result.Option)<0 ||
                    (uint)result.Priority>100 || (uint)result.Reason>32)return false;
                advice=result;
                return true;
            }
            catch(Exception){return false;}
        }
    }
}
