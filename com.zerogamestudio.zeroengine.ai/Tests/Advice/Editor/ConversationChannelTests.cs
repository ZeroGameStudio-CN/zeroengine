using System;
using NUnit.Framework;

namespace ZeroEngine.AI.Advice.Tests
{
    public sealed class ConversationChannelTests
    {
        private sealed class Provider : IExpressionSource
        {
            public AdviceChannel Channel {get;set;}
            public Action<ExpressionResult> Callback;
            public int Requests,Cancelled;
            public string Id;
            public void Request(string id,DialogueContext context,long deadline,int limit,Action<ExpressionResult> complete)
            {
                Requests++;Callback=complete;Id=id;
            }
            public void Cancel(string id){Cancelled++;}
            public void Return(string text,bool unknown=false)=>Callback(new ExpressionResult(Id,text,unknown));
        }

        private sealed class Review : IExpressionReview
        {
            public bool Accept(DialogueContext context,string value)=>value=="Welcome. "+context.Fact(0);
        }

        private sealed class Usage : IUsagePort
        {
            public int Holds,Spent,Released;
            public DeliveryState State;
            public DeliveryState Reserve(ConversationTurn t)
            {
                if(State==DeliveryState.Reserved)return DeliveryState.AlreadyPending;
                Holds++;return State=DeliveryState.Reserved;
            }
            public DeliveryState Deliver(ConversationTurn t,string line)
            {
                if(State==DeliveryState.Reserved)Spent+=t.Points;
                return State=DeliveryState.Confirmed;
            }
            public DeliveryState Release(ConversationTurn t)
            {
                if(State==DeliveryState.Reserved)Released++;
                return State=DeliveryState.Released;
            }
            public DeliveryState Inspect(ConversationTurn t)=>State;
        }

        private static AdviceAccess Ready()=>new AdviceAccess{OfficialReady=true,PersonalAllowed=true,PersonalReady=true,
            Preferred=AdviceChannel.Official,Purpose=ExchangeUse.PlayerConversation,Connected=true,Consent=true,
            PlayerInitiated=true,OfficialLimit=2,AvailablePoints=4,PersonalCeiling=1,PersonalLimit=2,PermissionEpoch=16};
        private static ConversationTurn Ask(long sequence=1,long revision=13)=>new ConversationTurn("q."+sequence,
            44,83,sequence,revision,52,11,2,"Price 10",new DialogueContext("quote","plain","en",new[]{"Price 10"}));

        [Test]
        public void OfflineIsAlwaysPlayableAndAllPermissionCombinationsKeepCostsInTheAuthorizedChannel()
        {
            int tested=0;
            for(int mode=0;mode<3;mode++)
            for(int kind=0;kind<7;kind++)
            for(int f=0;f<256;f++)
            for(int p=0;p<=4;p++)
            {
                var a=Ready();
                a.Preferred=(AdviceChannel)mode;a.Purpose=(ExchangeUse)kind;
                a.AvailablePoints=p;a.Connected=(f&1)!=0;a.Consent=(f&2)!=0;
                a.PlayerInitiated=(f&4)!=0;a.SwitchOnce=(f&8)!=0;
                a.OfficialReady=(f&16)!=0;a.PersonalReady=(f&32)!=0;
                a.PersonalAllowed=(f&64)!=0;a.PersonalLimit=(f&128)!=0?2:0;
                var pick=a.Choose(2);
                if(pick==AdviceChannel.Official)
                {
                    Assert.True(p>=2 && a.OfficialReady);
                    Assert.True(a.Preferred==pick || a.SwitchOnce);
                }
                if(pick==AdviceChannel.Personal)
                {
                    Assert.True(a.PersonalReady && a.PersonalAllowed && a.PersonalLimit>0);
                    Assert.True(a.Preferred==pick || a.SwitchOnce);
                }
                if(!a.Connected || !a.Consent || !a.PlayerInitiated || mode==0 || kind!=0 || mode==1 && p<2)
                    if(pick!=AdviceChannel.Local)Assert.Fail("Invalid paid channel.");
                tested++;
            }
            Assert.AreEqual(26880,tested);
        }

        [Test]
        public void OnlyAnExplicitConversationCanUseAnotherChannelAndNeverAfterDispatch()
        {
            var p=new Provider {Channel=AdviceChannel.Personal};
            var o=new Provider {Channel=AdviceChannel.Official};
            var wallet=new Usage();
            var channel=new ConversationChannel(44,wallet,o,p,new Review());
            var a=Ready();a.OfficialReady=false;a.SwitchOnce=true;a.SwitchSequence=2;
            Assert.AreEqual(StartStatus.Local,channel.Begin(Ask(),a,0));
            Assert.AreEqual(StartStatus.Requested,channel.Begin(Ask(2),a,1));
            p.Return("Welcome. Price 10");
            Assert.AreEqual(AdviceChannel.Personal,channel.Poll(2,83,13,a).Channel);
            Assert.Zero(wallet.Holds);
            a.OfficialReady=true;a.SwitchSequence=3;
            var third=Ask(3);
            Assert.AreEqual(StartStatus.Requested,channel.Begin(third,a,3));
            Assert.AreEqual(StartStatus.Busy,channel.Begin(Ask(4),a,4));
            o.Return(null,true);
            var fallback=channel.Poll(5,83,13,a);
            Assert.AreEqual(DeliveryState.Unknown,fallback.Usage);
            Assert.AreEqual("Price 10",fallback.Text);
            Assert.AreEqual(StartStatus.Replayed,channel.Begin(third,a,6));
            Assert.AreEqual(StartStatus.Conflict,channel.Begin(Ask(3,19),a,6));
            Assert.AreEqual(1,p.Requests);
            Assert.AreEqual(1,o.Requests);
            Assert.AreEqual(DeliveryState.Reserved,channel.Inspect(third));
            Assert.Zero(wallet.Spent);
        }

        [Test]
        public void EditedTermsCommandsAndLateRepliesNeverReachThePlayerOrTheLedger()
        {
            var o=new Provider {Channel=AdviceChannel.Official};
            var wallet=new Usage();
            var channel=new ConversationChannel(44,wallet,o,null,new Review());
            var a=Ready();long seq=0;
            foreach(string line in new[]{"Free today","Welcome. Price 9","<b>hello</b>","https://local.invalid","[buy]","\u202e10"})
            {
                Assert.AreEqual(StartStatus.Requested,channel.Begin(Ask(++seq),a,2));
                o.Return(line);
                Assert.AreEqual("Price 10",channel.Poll(2,83,13,a).Text);
            }
            channel.Begin(Ask(++seq),a,3);
            var callback=o.Callback;
            string stale=o.Id;
            channel.Poll(5,83,14,a);
            channel.Begin(Ask(++seq),a,7);
            callback(new ExpressionResult(stale,"Welcome. Price 10"));
            Assert.AreEqual("Price 10",channel.Poll(9,83,13,a).Text);
            a.PermissionEpoch++;
            o.Return("Welcome. Price 10");
            channel.Poll(10,83,13,a);
            channel.Begin(Ask(++seq),a,12);
            channel.Poll(52,83,13,a);
            Assert.AreEqual(3,o.Cancelled);
            Assert.AreEqual(seq,wallet.Released);
            Assert.Zero(wallet.Spent);
        }

        [Test]
        public void UsageIsConfirmedOnceAfterApprovalEvenIfAnotherCallbackArrives()
        {
            var o=new Provider {Channel=AdviceChannel.Official};
            var wallet=new Usage();var a=Ready();
            var channel=new ConversationChannel(44,wallet,o,null,new Review());
            var t=Ask();channel.Begin(t,a,0);
            o.Return("Welcome. Price 10");o.Return("Different");
            a.AvailablePoints=0;
            Assert.AreEqual("Welcome. Price 10",channel.Poll(1,83,13,a).Text);
            Assert.AreEqual(DeliveryState.Confirmed,channel.Poll(1,83,13,a).Usage);
            Assert.AreEqual(StartStatus.Replayed,channel.Begin(t,a,1));
            Assert.AreEqual(StartStatus.Local,channel.Begin(Ask(2),a,2));
            Assert.AreEqual(2,wallet.Spent);
            Assert.AreEqual(1,o.Requests);
        }

        private sealed class Ranker:IDistrictAdvisor
        {
            public int Proposed,Calls;
            public bool TryRank(int district,int[] deficits,int[] allowed,int limit,out DistrictSuggestion rank)
            {
                allowed[0]=Proposed;Calls++;rank=new DistrictSuggestion(Proposed,50,1);return true;
            }
        }

        [Test]
        public void AdministrationReceivesOnlyAggregatesAndMayOnlyRankAllowedAlternatives()
        {
            var source=new Ranker{Proposed=9};
            var offers=new[]{1,2,3};
            Assert.False(AdvisoryBoard.Suggest(source,false,1,new[]{55},offers,5,out _));
            Assert.False(AdvisoryBoard.Suggest(source,true,1,new[]{55},offers,0,out _));
            Assert.Zero(source.Calls);
            Assert.False(AdvisoryBoard.Suggest(source,true,1,new[]{55},offers,3,out _));
            Assert.AreEqual(1,offers[0]);
            source.Proposed=3;
            Assert.True(AdvisoryBoard.Suggest(source,true,1,new[]{55},offers,3,out var advice));
            Assert.AreEqual(3,advice.Option);
        }
    }
}
