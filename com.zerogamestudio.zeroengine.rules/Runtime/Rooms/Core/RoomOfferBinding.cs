using System;
using System.Collections.Generic;
using System.Linq;
namespace ZeroEngine.Rooms
{
    public sealed class RoomOfferBinding
    {
        public string OpportunityId {get;}
        public RoomId RoomId {get;}
        public string PresentationKey {get;}
        public RoomOfferBinding(string opportunity,RoomId room,string presentation)
        {
            if(string.IsNullOrWhiteSpace(opportunity)||!room.IsValid||presentation==null)throw new ArgumentException("Invalid frozen ordinary offer binding.");
            OpportunityId=opportunity;RoomId=room;PresentationKey=presentation;
        }
    }
    public static class RoomCandidatePicker
    {
        public static RoomId Choose(uint seed,string coordinate,IEnumerable<RoomCandidate> options)
        {
            var pool=(options??throw new ArgumentNullException(nameof(options))).OrderBy(p=>p.RoomId).ToArray();
            if(pool.Length==0||pool.Select(p=>p.RoomId).Distinct().Count()!=pool.Length)throw new ArgumentException("Candidate pool is empty/duplicated.");
            ulong count=0;foreach(var p in pool)count=checked(count+(ulong)p.Weight);
            ulong n=RoomPlanRandom.For(seed,"visited-room-offer",coordinate).Below(count);
            foreach(var p in pool){if(n<(ulong)p.Weight)return p.RoomId;n-=(ulong)p.Weight;}
            throw new InvalidOperationException("Candidate accounting differs.");
        }
    }
}
