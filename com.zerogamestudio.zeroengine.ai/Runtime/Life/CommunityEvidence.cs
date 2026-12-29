using System;
using System.Collections.Generic;
using System.Globalization;

namespace ZeroEngine.AI.Life
{
    [Serializable]
    public struct OpeningPost
    {
        public long Person;
        public string Trade;
    }

    // Incomplete and adoptive records do not fill the two biological birth-event fields.
    public enum FamilyFact { KnownParent, AdoptiveParent }
    [Serializable]
    public struct FamilyEvidence : IComparable<FamilyEvidence>
    {
        public long Child, Adult;
        public FamilyFact Fact;
        public string Record;
        public int CompareTo(FamilyEvidence b) =>
            Child!=b.Child ? Child.CompareTo(b.Child) : Adult.CompareTo(b.Adult);
    }

    [Serializable]
    public struct LessonProof
    {
        public long Number, Day, Student, Teacher;
        public string Skill;
        public int Minutes;
    }

    public sealed partial class PopulationDirector
    {
        private Dictionary<long,List<FamilyEvidence>> _documented;
        public long LastLessonReceipt => _lastLesson.Number;
        public long RetiredContacts => _relations.RetiredWeak;

        private void BuildEvidence()
        {
            long last=0;
            foreach(var post in _civic.Posts)
            {
                if(post.Person<=last || !_index.TryGetValue(post.Person,out int i) || i>=_initial ||
                   _people[i].StoryProtected || post.Trade==null || !_trades.ContainsKey(post.Trade))
                    throw new ArgumentException("Invalid opening post.");
                last=post.Person;
            }
            _documented=new Dictionary<long,List<FamilyEvidence>>();
            var references=new HashSet<string>(StringComparer.Ordinal);
            foreach(var f in _civic.Family)
            {
                if((uint)f.Fact>(uint)FamilyFact.AdoptiveParent || !CivicRules.ValidKey(f.Record) ||
                   !references.Add(f.Record) || f.Child==f.Adult || !_index.TryGetValue(f.Child,out int i) ||
                   !_index.TryGetValue(f.Adult,out int j) || i>=_initial || j>=_initial ||
                   _people[i].ParentA==f.Adult || _people[i].ParentB==f.Adult ||
                   _people[i].Partner==f.Adult ||
                   f.Fact==FamilyFact.KnownParent && _people[i].ParentA!=0)
                    throw new ArgumentException("Invalid family record.");
                if(!_documented.TryGetValue(f.Child,out var kin))
                    _documented.Add(f.Child,kin=new List<FamilyEvidence>());
                if(kin.Count>=4 || kin.Exists(a=>a.Adult==f.Adult) || kin.FindAll(a=>a.Fact==f.Fact).Count>=2)
                    throw new ArgumentException("Conflicting family records.");
                kin.Add(f);
            }
            if(_documented.Count==0)return;
            // Detect directed cycles independently of the order of IDs or the records in the file.
            var indegree=new int[_count];
            for(int i=0;i<_count;i++)
            {
                var p=_people[i];
                if(p.ParentA>0){indegree[_index[p.ParentA]]++;indegree[_index[p.ParentB]]++;}
                if(_documented.TryGetValue(p.Id,out var extra))
                    foreach(var f in extra)indegree[_index[f.Adult]]++;
            }
            var leaves=new Queue<int>();
            for(int i=0;i<_count;i++)if(indegree[i]==0)leaves.Enqueue(i);
            int seen=0;
            while(leaves.Count>0)
            {
                var p=_people[leaves.Dequeue()];
                seen++;
                if(p.ParentA>0)
                {
                    if(--indegree[_index[p.ParentA]]==0)leaves.Enqueue(_index[p.ParentA]);
                    if(--indegree[_index[p.ParentB]]==0)leaves.Enqueue(_index[p.ParentB]);
                }
                if(_documented.TryGetValue(p.Id,out var extra))
                    foreach(var f in extra)if(--indegree[_index[f.Adult]]==0)leaves.Enqueue(_index[f.Adult]);
            }
            if(seen!=_count)throw new ArgumentException("Cyclic parentage.");
        }

        private void ValidateDocumentedAges()
        {
            foreach(var f in _civic.Family)
            {
                var a=Find(f.Adult);var b=Find(f.Child);
                long ageA=a.AgeDays-(a.May(LifePermissions.Age)&&!a.StoryProtected?(a.Alive?Day:a.DiedOn):0);
                long ageB=b.AgeDays-(b.May(LifePermissions.Age)&&!b.StoryProtected?(b.Alive?Day:b.DiedOn):0);
                if(ageA<_rules.Adult*_rules.Year || ageA<=ageB ||
                    f.Fact==FamilyFact.KnownParent && ageA-ageB<_rules.Youth*_rules.Year)
                    throw new ArgumentException("Implausible documented parentage.");
            }
        }

        public FamilyEvidence[] DocumentsFor(long id)
        {
            if(!HasPerson(id))throw new ArgumentException("Unknown person.");
            return _documented.TryGetValue(id,out var rows)?rows.ToArray():Array.Empty<FamilyEvidence>();
        }

        private bool RelatedByEvidence(in LifeRecord a,in LifeRecord b)
        {
            if(_documented==null || _documented.Count==0)return false;
            var left=new HashSet<long>();
            var right=new HashSet<long>();
            AddAncestors(a,left,2);
            AddAncestors(b,right,2);
            return left.Overlaps(right);
        }

        private void AddAncestors(in LifeRecord p,HashSet<long> result,int depth)
        {
            result.Add(p.Id);
            if(depth==0)return;
            if(p.ParentA>0)
            {
                AddAncestors(Find(p.ParentA),result,depth-1);
                AddAncestors(Find(p.ParentB),result,depth-1);
            }
            if(_documented.TryGetValue(p.Id,out var records))
                foreach(var r in records)AddAncestors(Find(r.Adult),result,depth-1);
        }

        private void StartPost(in OpeningPost post)
        {
            int i=_index[post.Person];
            ref var p=ref _people[i];
            var t=_trades[post.Trade];
            var x=_identities[i];
            if(!EligibleWorker(p) || !CanOffer(p,x,t))throw new ArgumentException("Unqualified or occupied post.");
            x.Primary=t.Key;
            Occupy(p.District,t.Key);
        }

        internal void CheckOpening(CivicRules policy,IReadOnlyList<LifeRecord> opening)
        {
            var trusted=policy.Copy();
            if(trusted.Era!=_civic.Era || trusted.HomeOrigin!=_civic.HomeOrigin ||
               trusted.MaxDailyWorkMinutes!=_civic.MaxDailyWorkMinutes || trusted.SkillHours!=_civic.SkillHours ||
               trusted.AgeVariationYears!=_civic.AgeVariationYears ||
               !SameList(trusted.Anchors,_civic.Anchors) || !SameList(trusted.Family,_civic.Family) ||
               !SameList(trusted.Posts,_civic.Posts) || !SameList(trusted.Trades,_civic.Trades) ||
               !SameList(trusted.HistoryStarts,_civic.HistoryStarts) || trusted.Origins.Length!=_civic.Origins.Length)
                throw new ArgumentException("Wrong rules for this edition.");
            for(int k=0;k<trusted.Origins.Length;k++)
            {
                var x=trusted.Origins[k];var y=_civic.Origins[k];
                if(x.Key!=y.Key || x.Birthplace!=y.Birthplace || x.Culture!=y.Culture || x.Language!=y.Language ||
                   x.District!=y.District || x.FirstEra!=y.FirstEra || x.LastEra!=y.LastEra ||
                   x.Separator!=y.Separator || x.GivenFirst!=y.GivenFirst || x.Permits!=y.Permits || x.Weight!=y.Weight ||
                   !SameList(x.Surnames,y.Surnames) || !SameList(x.Given,y.Given) || !SameList(x.Peoples,y.Peoples))
                    throw new ArgumentException("Origin metadata changed.");
            }
            var known=new HashSet<long>();
            foreach(var template in opening)
            {
                if(!known.Add(template.Id) || !_index.TryGetValue(template.Id,out int i) || i>=_initial)
                    throw new ArgumentException("Initial person mapping lost.");
                var current=_people[i];
                if(template.StoryProtected!=current.StoryProtected || template.Permissions!=current.Permissions ||
                   template.District!=current.OriginDistrict || template.ParentA!=current.ParentA || template.ParentB!=current.ParentB ||
                   template.StoryProtected && (template.AgeDays!=current.AgeDays || template.Resolve!=current.Resolve ||
                       template.Sociability!=current.Sociability || template.Skill!=current.Skill || template.Empathy!=current.Empathy ||
                       template.Household!=current.Household || template.District!=current.District))
                    throw new ArgumentException("Protected or immutable fields differ from their owner.");
            }
        }

        private static bool SameList<T>(T[] a,T[] b)
        {
            if(a.Length!=b.Length)return false;
            for(int i=0;i<a.Length;i++)
                if(!EqualityComparer<T>.Default.Equals(a[i],b[i]))return false;
            return true;
        }

        public string QualifiedName(long id)
        {
            if(!HasPerson(id))throw new ArgumentException("Unknown person.");
            // Only for a disambiguation list. Never use this label to address gameplay commands.
            return _identities[_index[id]].FullName+" · "+id.ToString(CultureInfo.InvariantCulture);
        }
    }
}
