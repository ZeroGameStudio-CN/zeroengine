using System;
using System.Globalization;
using System.Text;

namespace ZeroEngine.AI.Life
{
    // Detached wire values. The host serializes fields with nulls and rejects unrecognized properties.
    [Serializable]
    public struct ViewPerson
    {
        public string worldId, personId;
        public ViewPerson(string world,long id)
        {
            if(!CivicRules.ValidKey(world) || id<1)throw new ArgumentException("Invalid person.");
            worldId=world;personId=id.ToString(CultureInfo.InvariantCulture);
        }
        internal bool Valid()=>CivicRules.ValidKey(worldId) &&
            long.TryParse(personId,NumberStyles.None,CultureInfo.InvariantCulture,out var number) &&
            number>0 && number.ToString(CultureInfo.InvariantCulture)==personId;
    }
    [Serializable]
    public struct ViewTicket
    {
        public string lease;
        public int sequence;
    }
    [Serializable]
    public struct ViewIdentity
    {
        public string source, appearanceSeed, authoredCharacter;
        public string[] coreTags;
    }
    [Serializable]
    public struct ViewOccupations
    {
        public string status,primary;
        public string[] others;
    }
    [Serializable]
    public struct ViewLife
    {
        public string ageStage;
        public int? ageYears;
        public string[] culturalContexts,visibleTraits;
        public string residency,resourceBand;
        public ViewOccupations occupations;
    }
    [Serializable]
    public struct ViewGrip
    {
        public string hand, function, state;
        public ViewGrip(string slot,string use,string pose){hand=slot;function=use;state=pose;}
    }
    [Serializable]
    public struct ViewAction
    {
        public string activity,workingAs,locomotion;
        public ViewGrip[] hands;
        public string[] conditions;

        public ViewAction(string activity,string movement="still",string role=null,
            ViewGrip[] held=null,string[] conditions=null)
        {
            this.activity=activity;workingAs=role;locomotion=movement;
            hands=held ?? Array.Empty<ViewGrip>();
            this.conditions=conditions ?? Array.Empty<string>();
        }
    }
    [Serializable]
    public abstract class ViewMessage
    {
        public string protocol,version,kind;
        public ViewPerson person;
        public ViewTicket binding;

        internal void Stamp(ViewPerson key,ViewTicket ticket,string type)
        {
            protocol="npc.presentation";version="0.1";kind=type;
            person=key;binding=ticket;
        }
        internal bool Header(string expected)=>protocol=="npc.presentation" && version=="0.1" &&
            kind==expected && person.Valid() && CivicRules.ValidKey(binding.lease) && binding.sequence>=1;
    }
    [Serializable]
    public sealed class ViewRelease:ViewMessage
    {
        public string reason;
        public bool IsValid()=>Header("release") && (reason=="hidden" || reason=="rebind" ||
            reason=="despawn" || reason=="session_end");
    }
    [Serializable]
    public sealed class ViewFeedback:ViewMessage
    {
        public string status,reason;
        public bool IsValid()=>Header("feedback") &&
            (status=="presented" || status=="released" ? reason==null :
                (status=="degraded" || status=="unavailable" || status=="stale" || status=="incompatible") &&
                CivicRules.ValidKey(reason));

        public static ViewFeedback For(ViewMessage message,string status,string reason=null)
        {
            if(message==null)throw new ArgumentNullException(nameof(message));
            var v=new ViewFeedback { status=status,reason=reason };
            v.Stamp(message.person,message.binding,"feedback");
            if(!v.IsValid())throw new ArgumentException("Invalid presentation result.");
            return v;
        }
    }

    [Serializable]
    public sealed class ViewSnapshot:ViewMessage
    {
        public ViewIdentity identity;
        public ViewLife life;
        public ViewAction action;

        private static bool Seed(string value)
        {
            if(value==null || value.Length!=16)return false;
            foreach(var c in value) if((c<'a'||c>'f') && (c<'0'||c>'9'))return false;
            return true;
        }

        private static bool Tag(string value)=>CivicRules.ValidKey(value) &&
            !value.StartsWith("asset.",StringComparison.Ordinal) && !value.StartsWith("sprite.",StringComparison.Ordinal) &&
            !value.StartsWith("atlas.",StringComparison.Ordinal) && !value.StartsWith("costume.",StringComparison.Ordinal) &&
            !value.StartsWith("balance.",StringComparison.Ordinal);

        private static bool Tags(string[] labels,int max)
        {
            if(labels==null || labels.Length>max)return false;
            for(int i=0;i<labels.Length;i++)
                if(!Tag(labels[i]) || Array.IndexOf(labels,labels[i])!=i)return false;
            return true;
        }

        public bool IsValid()
        {
            var o=life.occupations;
            if(!Header("snapshot") || !Tags(identity.coreTags,8) || !Tags(life.culturalContexts,8) ||
               !Tags(life.visibleTraits,12) || !Tags(action.conditions,12) || !Tags(o.others,8) ||
               !Tag(action.activity) || action.hands==null || action.hands.Length>2 ||
               life.ageYears<0 || life.ageYears>1000000000 ||
               (identity.source=="generated" ?
                  !Seed(identity.appearanceSeed) || identity.authoredCharacter!=null :
                  identity.source!="authored" || identity.appearanceSeed!=null || !Tag(identity.authoredCharacter)) ||
               o.primary!=null && (!Tag(o.primary) || Array.IndexOf(o.others,o.primary)>=0) ||
               o.primary==null && o.others.Length!=0 ||
               action.workingAs!=null && (o.status!="engaged" ||
                    action.workingAs!=o.primary && Array.IndexOf(o.others,action.workingAs)<0))return false;
            switch(life.ageStage){case "Child":case "Youth":case "WorkingAge":case "Elder":break;default:return false;}
            switch(life.resourceBand){case "unstated":case "strained":case "modest":case "secure":case "prosperous":break;default:return false;}
            switch(life.residency){case "resident":case "visitor":case "in_transit":break;default:return false;}
            switch(o.status)
            {
                case "engaged": if(o.primary==null)return false; break;
                case "other":case "dependent":case "apprentice":case "between_jobs":case "retired":
                    if(o.primary!=null)return false;break;
                default:return false;
            }
            switch(action.locomotion)
            {
                case "still":case "walking":case "running":case "seated":case "riding":case "aboard":case "other":break;
                default:return false;
            }
            for(int i=0;i<action.hands.Length;i++)
            {
                var g=action.hands[i];
                if(!Tag(g.function) || !Tag(g.state) ||
                    (action.hands.Length==2 ? g.hand!=(i==0?"left":"right") :
                        g.hand!="left" && g.hand!="right" && g.hand!="both"))return false;
            }
            return true;
        }

        // Only called after validation. Separators are outside the tag alphabet, and null is
        // distinct from all legal values. Keep no reference to mutable arrays from a caller.
        internal string StableKey()=>identity.source+"|"+identity.appearanceSeed+"|"+identity.authoredCharacter+
            "|"+string.Join(",",identity.coreTags);
        internal string ContentKey()
        {
            var b=new StringBuilder(StableKey());
            b.Append('|').Append(life.ageStage).Append('|').Append(life.ageYears?.ToString(CultureInfo.InvariantCulture))
              .Append('|').Append(string.Join(",",life.culturalContexts)).Append('|').Append(life.residency)
              .Append('|').Append(life.resourceBand).Append('|').Append(life.occupations.status)
              .Append('|').Append(life.occupations.primary).Append('|').Append(string.Join(",",life.occupations.others))
              .Append('|').Append(string.Join(",",life.visibleTraits)).Append('|').Append(action.activity)
              .Append('|').Append(action.workingAs).Append('|').Append(action.locomotion)
              .Append('|').Append(string.Join(",",action.conditions));
            foreach(var g in action.hands)b.Append('|').Append(g.hand).Append(',').Append(g.function).Append(',').Append(g.state);
            return b.ToString();
        }
    }
}
