using System;
using System.Threading.Tasks;

namespace ZeroEngine.AI.Life
{
    /// <summary>Used only with pure data owners. No camera, Unity object, UI, live inventory callback,
    /// network or unstaged event source may be touched by the background implementation.</summary>
    public interface ICalendarOwner
    {
        long Day { get; }
        bool WaitingForReceipts { get; }
        void AdvanceOneDay();
    }

    public enum CalendarStatus { Ready, Running, ReceiptRequired, Faulted, Detached }

    /// <summary>Single owner and one in-flight slice. Its only writer runs independent of rendering.
    /// Ownership passes by reference, never through a second population. Observe completion by polling
    /// the handle from the host. A partial failure quarantines state for checkpoint recovery.</summary>
    public sealed class CalendarWorker<T> where T:class,ICalendarOwner
    {
        private T _owner;
        private Task _slice;
        private volatile bool _stop;
        private long _requested,_committed;
        private Exception _fault;
        public long CommittedThrough=>_committed;
        public long Backlog=>_requested-_committed;
        public Exception Fault=>_fault;

        public CalendarWorker(ref T owner)
        {
            if(owner==null || owner.Day<0)throw new ArgumentException("Missing calendar owner.");
            _owner=owner;
            _requested=_committed=owner.Day;
            owner=null;
        }

        /// <summary>Call from the host thread. Target dates coalesce. This never waits for the worker.</summary>
        public CalendarStatus Pump(long target,int maxDays)
        {
            if(_owner==null || target<_committed || target>=long.MaxValue || maxDays<1 || maxDays>366)
                throw new ArgumentException("Invalid target or detached calendar.");
            _requested=Math.Max(target,_requested);
            var state=Poll();
            if(state!=CalendarStatus.Ready || _committed>=_requested)return state;
            _stop=false;
            long stop=_committed+Math.Min(maxDays,_requested-_committed);
            _slice=Task.Run(()=>
            {
                while(!_stop && _owner.Day<stop && !_owner.WaitingForReceipts)
                {
                    long previous=_owner.Day;
                    _owner.AdvanceOneDay();
                    if(_owner.Day!=previous+1)throw new InvalidOperationException("Incomplete calendar boundary.");
                }
            });
            return CalendarStatus.Running;
        }

        public void PauseAfterDay()=>_stop=true;
        public CalendarStatus Poll()
        {
            if(_owner==null)return CalendarStatus.Detached;
            if(_slice!=null)
            {
                if(!_slice.IsCompleted)return CalendarStatus.Running;
                if(_slice.IsFaulted)_fault=_slice.Exception.GetBaseException();
                if(_slice.IsCanceled)_fault=new OperationCanceledException();
                _slice=null;
                if(_fault==null)_committed=_owner.Day;
            }
            if(_fault!=null)return CalendarStatus.Faulted;
            return _owner.WaitingForReceipts?CalendarStatus.ReceiptRequired:CalendarStatus.Ready;
        }

        public bool TryDetach(out T owner)
        {
            owner=null;
            var state=Poll();
            if(state!=CalendarStatus.Ready && state!=CalendarStatus.ReceiptRequired)return false;
            owner=_owner;_owner=null;
            return true;
        }
    }

    public sealed partial class PopulationDirector:ICalendarOwner
    {
        bool ICalendarOwner.WaitingForReceipts=>Pending!=null || _needsReceipts;
        void ICalendarOwner.AdvanceOneDay()=>AdvanceTo(Day+1,1);
    }
}
