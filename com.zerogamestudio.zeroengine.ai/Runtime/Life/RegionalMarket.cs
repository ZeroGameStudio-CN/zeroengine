using System;
using System.Collections.Generic;

namespace ZeroEngine.AI.Life
{
    [Serializable]
    public struct MarketPolicy
    {
        public string Goods;
        public int BasePrice,UnitCost,StallCost,Freight,Risk,MaxPremium,Elasticity,Step,Review,
            DemandWindow,Threshold,MinimumDuration,QuoteLife,Capacity;
        public bool Essential;
        public void Validate()
        {
            if(!CivicRules.ValidKey(Goods) || BasePrice<1 || BasePrice>1000000 || (uint)UnitCost>1000000 ||
               (uint)StallCost>100000000 || (uint)Freight>100000000 || (uint)Risk>100000000 ||
               (uint)MaxPremium>1000 || (uint)Elasticity>4000 || Step<1 || Step>1000000 ||
               Review<1 || Review>1440 || DemandWindow<1 || DemandWindow>1440 || Threshold<1 ||
               Threshold>Capacity || (uint)MinimumDuration>1440 || QuoteLife<1 || QuoteLife>1440 ||
               Capacity<1 || Capacity>200000)throw new ArgumentException("Invalid market policy.");
        }
    }

    [Serializable]
    public struct MarketInquiry
    {
        public long Person,Since,Through;
        public int Ceiling;
    }
    [Serializable]
    public struct MarketHold
    {
        public long Number,Buyer,Seller,Until,PriceRevision;
        public int Price;
    }
    [Serializable]
    public sealed class MarketCheckpoint
    {
        public int Format,District,Price;
        public long Session,Now,LastReview,Revision,Issued;
        public MarketPolicy Policy;
        public MarketInquiry[] Buyers;
        public MarketHold[] Holds;
    }

    /// <summary>The authority is this exact grant. Restoring a world reissues its grants to the new owner.</summary>
    public sealed class MarketTicket
    {
        public MarketHold Terms { get; }
        internal MarketTicket(MarketHold terms){Terms=terms;}
    }

    /// <summary>One region and commodity. The book owns demand and reservations only.
    /// Stock, owner consent, eligibility, payment and physical delivery are external facts.</summary>
    public sealed class RegionalMarket
    {
        private readonly Dictionary<long,MarketInquiry> _buyers=new Dictionary<long,MarketInquiry>();
        private readonly Dictionary<long,MarketTicket> _holds=new Dictionary<long,MarketTicket>();
        private readonly List<long> _expired=new List<long>();
        private readonly MarketPolicy _config;
        private readonly long _session;
        private readonly int _district;
        private long _review,_issued;
        private bool _settling;
        public int Price { get; private set; }
        public long Now { get; private set; }
        public long Revision { get; private set; }
        public int Reserved=>_holds.Count;
        public int Interest=>_buyers.Count;

        public RegionalMarket(long session,int district,MarketPolicy policy)
        {
            policy.Validate();
            if(session<1 || district<1)throw new ArgumentException("Missing marketplace.");
            _config=policy;_session=session;_district=district;Price=policy.BasePrice;Revision=1;
        }

        public void Advance(long minute)
        {
            if(_settling || minute<Now || minute>=long.MaxValue-2880)throw new InvalidOperationException("Bad market clock.");
            if(minute==Now)return;
            Now=minute;
            _expired.Clear();
            foreach(var pair in _buyers)if(pair.Value.Through<=minute)_expired.Add(pair.Key);
            foreach(long id in _expired)_buyers.Remove(id);
            _expired.Clear();
            foreach(var pair in _holds)if(pair.Value.Terms.Until<=minute)_expired.Add(pair.Key);
            foreach(long id in _expired)_holds.Remove(id);
        }

        public bool Inquire(long person,int cash,int willingness,bool present,bool wants)
        {
            if(_settling || person<1 || cash<0 || willingness<0)return false;
            int ceiling=Math.Min(cash,willingness);
            if(!present || !wants || ceiling<_config.BasePrice){_buyers.Remove(person);return false;}
            bool existing=_buyers.TryGetValue(person,out var inquiry);
            if(!existing && _buyers.Count>=_config.Capacity)return false;
            _buyers[person]=new MarketInquiry { Person=person,Since=existing?inquiry.Since:Now,
                Through=Now+_config.DemandWindow,Ceiling=ceiling };
            return true;
        }

        private int Demand(int price,int minimum)
        {
            int n=0;
            foreach(var item in _buyers.Values)
                if(item.Ceiling>=price && Now-item.Since>=minimum && !_holds.ContainsKey(item.Person))n++;
            return n;
        }

        public int ReservedBy(long seller)
        {
            int n=0;
            foreach(var item in _holds.Values)if(item.Terms.Seller==seller)n++;
            return n;
        }

        public bool ShouldOpen(int available,int attainable,int probability,int cash,bool informed,bool permitted)
        {
            if(!informed || !permitted || available<0 || attainable<0 || (uint)probability>1000 ||
               cash<_config.StallCost+_config.Freight || (long)available+attainable==0)return false;
            int demand=Demand(_config.BasePrice,_config.MinimumDuration);
            if(demand<_config.Threshold)return false;
            long units=Math.Min(demand,(long)available+attainable);
            long margin=units*(_config.BasePrice-_config.UnitCost)*probability;
            long cost=1000L*(_config.StallCost+_config.Freight+_config.Risk);
            return margin>cost;
        }

        private static int Upper(MarketPolicy policy)=>policy.Essential?policy.BasePrice:
            (int)((policy.BasePrice*(1000L+policy.MaxPremium)+500)/1000);

        public bool Reprice(int inStock,bool tradePermitted)
        {
            if(_settling || inStock<0 || Now-_review<_config.Review)return false;
            _review=Now;
            int demand=Demand(_config.BasePrice,0);
            int free=Math.Max(0,inStock-Reserved);
            if(free==0 && demand>0 && tradePermitted)return false;
            int goal=_config.BasePrice;
            if(tradePermitted && demand>free && !_config.Essential)
            {
                long denom=1000L*demand;
                long increment=((long)goal*_config.Elasticity*(demand-free)+denom/2)/denom;
                goal=(int)Math.Min(Upper(_config),goal+increment);
            }
            if(Price==goal)return false;
            Price+=Math.Sign(goal-Price)*Math.Min(_config.Step,Math.Abs(goal-Price));
            Revision++;
            return true;
        }

        public MarketTicket Reserve(long seller,long buyer,int stock,bool trading)
        {
            if(_settling || seller==buyer || seller<1 || !trading || stock<=ReservedBy(seller) ||
               _holds.ContainsKey(buyer) || _holds.Count>=_config.Capacity || _issued==long.MaxValue ||
               !_buyers.TryGetValue(buyer,out var interest) || interest.Ceiling<Price)return null;
            var grant=new MarketTicket(new MarketHold{Number=++_issued,Buyer=buyer,Seller=seller,Price=Price,
                Until=Now+_config.QuoteLife,PriceRevision=Revision});
            _holds.Add(buyer,grant);
            return grant;
        }

        public MarketTicket Held(long buyer)=>_holds.TryGetValue(buyer,out var t)?t:null;
        public bool Cancel(MarketTicket ticket)=>!_settling && ticket!=null &&
            ReferenceEquals(ticket,Held(ticket.Terms.Buyer)) && _holds.Remove(ticket.Terms.Buyer);

        public bool TrySettle(MarketTicket ticket,long buyer,long seller,Func<MarketHold,bool> commit)
        {
            if(_settling || ticket==null || commit==null || !ReferenceEquals(ticket,Held(buyer)) ||
                ticket.Terms.Seller!=seller || Now>=ticket.Terms.Until)return false;
            _settling=true;
            try
            {
                if(!commit(ticket.Terms))return false;
                _holds.Remove(buyer);
                _buyers.Remove(buyer);
                return true;
            }
            finally{_settling=false;}
        }

        public MarketCheckpoint Capture()
        {
            if(_settling)throw new InvalidOperationException("Uncommitted transaction.");
            var buyers=new MarketInquiry[_buyers.Count];
            _buyers.Values.CopyTo(buyers,0);
            var holds=new MarketHold[Reserved];
            int i=0;
            foreach(var ticket in _holds.Values)holds[i++]=ticket.Terms;
            Array.Sort(buyers,(a,b)=>a.Person.CompareTo(b.Person));
            Array.Sort(holds,(a,b)=>a.Number.CompareTo(b.Number));
            return new MarketCheckpoint{Format=1,District=_district,Session=_session,Now=Now,Policy=_config,
                Price=Price,LastReview=_review,Revision=Revision,Issued=_issued,Buyers=buyers,Holds=holds};
        }

        public static RegionalMarket Restore(long session,int district,MarketPolicy policy,MarketCheckpoint s)
        {
            var result=new RegionalMarket(session,district,policy);
            if(s==null || s.Format!=1 || s.Session!=session || s.District!=district || !policy.Equals(s.Policy) ||
               s.Price<policy.BasePrice || s.Price>Upper(policy) || s.LastReview<0 || s.LastReview>s.Now ||
               s.Revision<1 || s.Revision>s.LastReview/policy.Review+1 || s.Issued<0 || s.Buyers==null ||
               s.Holds==null || s.Buyers.Length>policy.Capacity || s.Holds.Length>policy.Capacity)
                throw new ArgumentException("Invalid market header.");
            result.Advance(s.Now);
            result.Price=s.Price;result._review=s.LastReview;result.Revision=s.Revision;result._issued=s.Issued;
            foreach(var b in s.Buyers)
                if(b.Person<1 || b.Since<0 || b.Since>s.Now || b.Through<=s.Now || b.Through>s.Now+policy.DemandWindow ||
                   b.Ceiling<policy.BasePrice || !result._buyers.TryAdd(b.Person,b))
                    throw new ArgumentException("Invalid market interest.");
            var issued=new HashSet<long>();
            foreach(var h in s.Holds)
                if(h.Buyer<=0 || h.Seller<=0 || h.Buyer==h.Seller || h.Number<1 || h.Number>s.Issued ||
                   h.PriceRevision<1 || h.PriceRevision>s.Revision || h.Until<=s.Now || h.Until>s.Now+policy.QuoteLife ||
                   h.Price<policy.BasePrice || h.Price>Upper(policy) || !issued.Add(h.Number) ||
                   !result._holds.TryAdd(h.Buyer,new MarketTicket(h)))
                    throw new ArgumentException("Invalid reservation.");
            return result;
        }
    }
}
