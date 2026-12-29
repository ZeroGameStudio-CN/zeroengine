using System;
using System.Collections.Generic;

namespace ZeroEngine.AI.Life
{
    public enum ServiceClaimType { Deposit, Loan, EarnedPay }
    [Serializable]
    public struct ServiceClaim
    {
        public long Number,Party,RecordedOn;
        public ServiceClaimType Kind;
        public int Money,Units;
    }

    [Serializable]
    public struct ServiceCharter
    {
        public string Key,Qualification;
        public long Founder;
        public bool FixedTitle;
        public int MaximumClaims;
    }

    [Serializable]
    public sealed class ServiceCheckpoint
    {
        public int Format;
        public long Revision,Proprietor,Operator,Employee,LastClaim;
        public ServiceCharter Charter;
        public ServiceClaim[] Pending;
    }

    public readonly struct ServiceChange
    {
        public readonly long Revision,Current,Candidate;
        public readonly bool TransferTitle,Authorized,Consents,AcceptsObligations;
        public ServiceChange(long revision,long current,long candidate,bool transferTitle,
            bool authorized,bool consents,bool acceptsObligations)
        {
            Revision=revision;Current=current;Candidate=candidate;TransferTitle=transferTitle;
            Authorized=authorized;Consents=consents;AcceptsObligations=acceptsObligations;
        }
    }

    /// <summary>One business identity. Its own ledger accounts never move when an operator or
    /// proprietor changes. Unsettled obligations survive absence, transfer and suspension.</summary>
    public sealed class ServiceRights
    {
        private readonly ServiceCharter _charter;
        private readonly SortedDictionary<long,ServiceClaim> _due=new SortedDictionary<long,ServiceClaim>();
        private bool _busy;
        public long Revision {get;private set;}
        public long Proprietor {get;private set;}
        public long Operator {get;private set;}
        public long Employee {get;private set;}
        public long LastClaim {get;private set;}
        public string Qualification=>_charter.Qualification;
        public string Key=>_charter.Key;
        public bool Staffed=>Operator>0;
        public int Pending=>_due.Count;
        public long ReservedUnits {get;private set;}
        public long Owed {get;private set;}

        public ServiceRights(in ServiceCharter charter)
        {
            if(!CivicRules.ValidKey(charter.Key) || !CivicRules.ValidKey(charter.Qualification) ||
               charter.Founder<1 || charter.MaximumClaims<1 || charter.MaximumClaims>100000)
                throw new ArgumentException("Invalid charter.");
            _charter=charter;
            Proprietor=Operator=charter.Founder;
        }

        public bool Transfer(in ServiceChange change,bool qualified,bool available)
        {
            if(_busy || change.Revision!=Revision || change.Current!=Proprietor || !change.Authorized ||
               change.Candidate<1 || change.TransferTitle && (_charter.FixedTitle || change.Candidate==Proprietor) ||
               !change.TransferTitle && Operator==change.Candidate || !change.Consents || !qualified || !available ||
               (Pending>0 || Employee!=0) && !change.AcceptsObligations)return false;
            if(change.TransferTitle)Proprietor=change.Candidate;
            Operator=change.Candidate;
            Revision++;
            return true;
        }

        public bool Suspend(long revision,long acting)
        {
            if(_busy || revision!=Revision || acting<=0 || Operator!=acting)return false;
            Operator=0;Revision++;
            return true;
        }

        public bool Employ(long revision,long person,bool consent)
        {
            if(_busy || !Staffed || revision!=Revision || person<=0 || !consent ||
               person==Operator || Employee!=0)return false;
            Employee=person;Revision++;return true;
        }
        public bool EndEmployment(long revision,long person,bool authorized)
        {
            if(_busy || !authorized || revision!=Revision || person<=0 || Employee!=person)return false;
            Employee=0;Revision++;return true;
        }

        private static bool Valid(in ServiceClaim claim)=>claim.Number>0 && claim.Party>0 && claim.RecordedOn>=0 &&
            (uint)claim.Kind<=(uint)ServiceClaimType.EarnedPay && claim.Money>0 &&
            (claim.Kind==ServiceClaimType.Deposit?claim.Units>0:claim.Units==0);

        private void Record(in ServiceClaim claim)
        {
            _due.Add(claim.Number,claim);
            ReservedUnits+=claim.Units;
            Owed+=claim.Money;
        }

        /// <summary>The callback posts the actual receipt, including noncash labor evidence.
        /// Refusal cannot leave a phantom claim or advance the revision.</summary>
        public bool Register(long revision,in ServiceClaim value,int stock,Func<ServiceClaim,bool> confirm)
        {
            if(_busy || !Staffed || revision!=Revision || !Valid(value) || !CanAssignClaim(value) ||
               stock<ReservedUnits+value.Units || confirm==null)return false;
            _busy=true;
            try
            {
                if(!confirm(value))return false;
                Record(value);LastClaim=value.Number;Revision++;
                return true;
            }
            finally{_busy=false;}
        }

        private bool CanAssignClaim(in ServiceClaim value)=>Pending<_charter.MaximumClaims &&
            LastClaim<long.MaxValue/2 && value.Number==LastClaim+1 &&
            (value.Kind!=ServiceClaimType.EarnedPay || value.Party==Employee);

        public bool Fulfill(long revision,long number,long claimant,Func<ServiceClaim,bool> post)
        {
            if(_busy || revision!=Revision || !_due.TryGetValue(number,out var due) ||
               claimant!=due.Party || post==null)return false;
            _busy=true;
            try
            {
                if(!post(due))return false;
                _due.Remove(number);ReservedUnits-=due.Units;Owed-=due.Money;
                Revision++;return true;
            }
            finally{_busy=false;}
        }

        public ServiceCheckpoint Capture()
        {
            if(_busy)throw new InvalidOperationException("Uncommitted service transfer.");
            var pending=new ServiceClaim[Pending];
            _due.Values.CopyTo(pending,0);
            return new ServiceCheckpoint{Format=1,Charter=_charter,Revision=Revision,Proprietor=Proprietor,
                Operator=Operator,Employee=Employee,LastClaim=LastClaim,Pending=pending};
        }

        public static ServiceRights Restore(in ServiceCharter trusted,ServiceCheckpoint save,long day,int stock)
        {
            var value=new ServiceRights(trusted);
            if(save==null || save.Format!=1 || !trusted.Equals(save.Charter) ||
               save.Revision<0 || save.Revision>long.MaxValue/2 || save.Proprietor<1 ||
               trusted.FixedTitle && save.Proprietor!=trusted.Founder || save.Operator<0 || save.Employee<0 ||
               save.LastClaim<0 || save.LastClaim>save.Revision || save.Pending==null || save.Pending.Length>trusted.MaximumClaims ||
               save.LastClaim<save.Pending.Length || save.Revision-save.LastClaim<save.LastClaim-save.Pending.Length)
                throw new ArgumentException("Incompatible service ledger.");
            value.Revision=save.Revision;value.Proprietor=save.Proprietor;value.Operator=save.Operator;
            value.Employee=save.Employee;value.LastClaim=save.LastClaim;
            foreach(var c in save.Pending)
            {
                if(!Valid(c) || c.RecordedOn>day || c.Number>value.LastClaim || value._due.ContainsKey(c.Number))
                    throw new ArgumentException("Invalid service claim.");
                value.Record(c);
            }
            if(stock<value.ReservedUnits)throw new ArgumentException("Unbacked stock.");
            return value;
        }
    }
}
