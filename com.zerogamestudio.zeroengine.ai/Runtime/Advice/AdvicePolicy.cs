using System;
using System.Collections.Generic;

namespace ZeroEngine.AI.Advice
{
    public enum AdviceChannel { Local, Official, Personal }
    public enum ExchangeUse { PlayerConversation, Background, Story, Purchase, Battle, Replay, Administration }

    /// <summary>Runtime permissions and observations supplied by the host. No endpoint, credential or
    /// transferable service authority belongs to conversation data or a gameplay save.</summary>
    public struct AdviceAccess
    {
        public AdviceChannel Preferred;
        public ExchangeUse Purpose;
        public bool Connected,Consent,PlayerInitiated,PersonalAllowed,PersonalReady,OfficialReady,SwitchOnce;
        public int AvailablePoints,OfficialLimit,PersonalLimit,PersonalCeiling;
        public long PermissionEpoch,SwitchSequence;

        public AdviceChannel Choose(int cost)
        {
            if(cost<0 || !Connected || !Consent || !PlayerInitiated || Purpose!=ExchangeUse.PlayerConversation ||
                PermissionEpoch<1 || Preferred==AdviceChannel.Local)return AdviceChannel.Local;
            bool personal=PersonalAllowed && PersonalReady && PersonalLimit>0 && PersonalCeiling>0 &&
                PersonalCeiling<=PersonalLimit;
            bool sufficient=cost>0 && cost<=AvailablePoints && cost<=OfficialLimit;
            if(Preferred==AdviceChannel.Official)
            {
                if(!sufficient)return AdviceChannel.Local;
                if(OfficialReady)return AdviceChannel.Official;
                return SwitchOnce && personal?AdviceChannel.Personal:AdviceChannel.Local;
            }
            if(Preferred!=AdviceChannel.Personal)return AdviceChannel.Local;
            if(personal)return AdviceChannel.Personal;
            return SwitchOnce && sufficient && OfficialReady?AdviceChannel.Official:AdviceChannel.Local;
        }

        public bool StillPermits(AdviceChannel channel,long epoch,int cap)
        {
            if(epoch!=PermissionEpoch || !Consent || !PlayerInitiated || !Connected ||
               Purpose!=ExchangeUse.PlayerConversation || cap<=0 ||
               channel!=Preferred && !SwitchOnce)return false;
            // A hold has already reduced the available balance. Recheck consent and the quoted cap instead.
            return channel==AdviceChannel.Official?OfficialReady && cap<=OfficialLimit:
                channel==AdviceChannel.Personal && PersonalAllowed && PersonalReady && cap<=PersonalLimit;
        }
    }

    /// <summary>Only bounded public information. Facts, numbers and available actions are rendered
    /// by the host. An expression provider may select a supplied line or offer a candidate for review.</summary>
    public sealed class DialogueContext
    {
        private readonly string[] _facts;
        public string Intent { get; }
        public string Voice { get; }
        public string Locale { get; }
        public int Count=>_facts.Length;
        public string Fact(int index)=>_facts[index];

        internal static bool Tag(string key)
        {
            if(string.IsNullOrEmpty(key) || key.Length>96)return false;
            foreach(char c in key)
                if(!(c>='a' && c<='z' || c>='0' && c<='9' || c=='.' || c=='_' || c=='-'))return false;
            return true;
        }
        internal static bool Plain(string line,int max)
        {
            if(string.IsNullOrWhiteSpace(line) || line.Length>max || line.Contains("://") ||
               line.IndexOf("www.",StringComparison.OrdinalIgnoreCase)>=0)return false;
            foreach(char c in line)
                if(char.IsControl(c) || char.IsSurrogate(c) || c=='<' || c=='>' || c=='[' || c==']' ||
                   c=='{' || c=='}' || c=='\\' || char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format)
                    return false;
            return true;
        }

        public DialogueContext(string intent,string voice,string locale,IReadOnlyList<string> known)
        {
            if(!Tag(intent) || !Tag(voice) || !Tag(locale) || known==null || known.Count<1 || known.Count>6)
                throw new ArgumentException("Invalid permitted conversation.");
            _facts=new string[known.Count];
            for(int i=0;i<known.Count;i++)
            {
                if(!Plain(known[i],160))throw new ArgumentException("Invalid public fact.");
                _facts[i]=known[i];
            }
            Intent=intent;Voice=voice;Locale=locale;
        }
    }

    /// <summary>Private business context retained on the host. The text generator receives Context
    /// and a request correlation ID only, never the person, session or permission registry.</summary>
    public sealed class ConversationTurn
    {
        public string Id { get; }
        public long Session { get; }
        public long Person { get; }
        public long Sequence { get; }
        public long Revision { get; }
        public long Expires { get; }
        public int Quote { get; }
        public int Points { get; }
        public string Original { get; }
        public DialogueContext Context { get; }

        public ConversationTurn(string id,long session,long person,long sequence,long revision,long expires,
            int quote,int points,string original,DialogueContext context)
        {
            if(!DialogueContext.Tag(id) || session<1 || person<1 || sequence<1 || revision<1 || expires<=0 ||
                quote<1 || points<0 || !DialogueContext.Plain(original,640) || context==null)
                throw new ArgumentException("Invalid turn.");
            Id=id;Session=session;Person=person;Sequence=sequence;Revision=revision;Expires=expires;
            Quote=quote;Points=points;Original=original;Context=context;
        }

        internal bool Same(ConversationTurn b)
        {
            if(b==null || Id!=b.Id || Session!=b.Session || Person!=b.Person || Sequence!=b.Sequence ||
               Revision!=b.Revision || Expires!=b.Expires || Quote!=b.Quote || Points!=b.Points ||
               Original!=b.Original || Context.Intent!=b.Context.Intent || Context.Voice!=b.Context.Voice ||
               Context.Locale!=b.Context.Locale || Context.Count!=b.Context.Count)return false;
            for(int i=0;i<Context.Count;i++)if(Context.Fact(i)!=b.Context.Fact(i))return false;
            return true;
        }
    }

    // Accepted lines are checked by an independent local content gate. A proposed intent never executes.
    public interface IExpressionReview
    {
        bool Accept(DialogueContext context,string expression);
    }
    public interface IExpressionSource
    {
        AdviceChannel Channel { get; }
        void Request(string request,DialogueContext context,long deadline,int cap,Action<ExpressionResult> completion);
        void Cancel(string request);
    }

    public enum DeliveryState { None, Reserved, AlreadyPending, Confirmed, Released, Rejected, Unknown, Compensated }
    public interface IUsagePort
    {
        DeliveryState Reserve(ConversationTurn turn);
        DeliveryState Deliver(ConversationTurn turn,string approvedLine);
        DeliveryState Release(ConversationTurn turn);
        DeliveryState Inspect(ConversationTurn turn);
    }

    public readonly struct ExpressionResult
    {
        public readonly string Request,Expression;
        public readonly bool Uncertain;
        public ExpressionResult(string request,string expression,bool uncertain=false)
        { Request=request;Expression=expression;Uncertain=uncertain; }
    }

    public readonly struct ResponseLine
    {
        public readonly AdviceChannel Channel;
        public readonly string Text;
        public readonly DeliveryState Usage;
        public ResponseLine(AdviceChannel channel,string text,DeliveryState usage)
        {Channel=channel;Text=text;Usage=usage;}
    }
}
