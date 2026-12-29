using System;

namespace ZeroEngine.AI.Life
{
    public sealed partial class PopulationDirector
    {
        /// <summary>Confirmed lessons are independent of employment, wages and rumours. The host owns
        /// the lesson timetable and teacher availability. One student may train once per day.</summary>
        public WorkStatus ConfirmLesson(in LessonProof proof)
        {
            if(!HasIdentities || proof.Number<1 || proof.Number>long.MaxValue/2)return WorkStatus.Invalid;
            if(proof.Number==_lastLesson.Number)return proof.Equals(_lastLesson)?WorkStatus.Replay:WorkStatus.Conflict;
            if(proof.Number<_lastLesson.Number)return WorkStatus.Stale;
            if(proof.Number!=_lastLesson.Number+1 || proof.Day!=Day || proof.Minutes<1 || proof.Minutes>240 ||
               !CanEdit(proof.Student,out var learner) || learner.LastStudyDay==Day ||
               !HasPerson(proof.Teacher) || !CivicRules.ValidKey(proof.Skill))return WorkStatus.Invalid;
            var a=Find(proof.Student);
            var b=Find(proof.Teacher);
            int minutes=learner.LastWorkDay==Day?learner.LastMinutes+learner.OtherMinutes:0;
            if(!CanMeet(a,b) || !a.May(LifePermissions.Work) || !b.May(LifePermissions.Social) || b.Unsettled ||
                a.Health!=Wellbeing.Well || b.Health!=Wellbeing.Well ||
                a.Stage(_rules)==LifeStage.Child || b.AgeDays<_rules.Adult*_rules.Year ||
                minutes+proof.Minutes>_civic.MaxDailyWorkMinutes)return WorkStatus.Invalid;
            int level=Expertise(_identities[_index[b.Id]],proof.Skill);
            for(int i=0;i<learner.Skills.Length;i++)
            {
                ref var course=ref learner.Skills[i];
                if(course.Skill!=proof.Skill || level<=course.Value(_civic.SkillHours))continue;
                course.StudyMinutes+=proof.Minutes;
                course.Mentor=b.Id;
                learner.LastLesson=proof.Skill;
                learner.StudyMinutesToday=proof.Minutes;
                learner.LastStudyDay=Day;
                _lastLesson=proof;
                return WorkStatus.Applied;
            }
            return WorkStatus.Invalid;
        }

        private void ValidateLearning(in LifeRecord p,ResidentIdentity x)
        {
            if(x.LastStudyDay < -1 || x.LastStudyDay>Day || (uint)x.StudyMinutesToday>240 ||
               (x.LastStudyDay<0 ? x.LastLesson!="" || x.StudyMinutesToday!=0 :
                    !CivicRules.ValidKey(x.LastLesson) || x.StudyMinutesToday<1) ||
                x.LastStudyDay==x.LastWorkDay &&
                (long)x.StudyMinutesToday+x.LastMinutes+x.OtherMinutes>_civic.MaxDailyWorkMinutes ||
                x.Skills.Length>_civic.Trades.Length)
                throw new ArgumentException("Invalid lesson history.");
            long total=0;
            bool match=false;
            foreach(var q in x.Skills)
            {
                if(q.StudyMinutes<0 || q.StudyMinutes>(Day+1)*240 || q.WorkMinutes<0 ||
                   q.WorkMinutes>(Day+1)*_civic.MaxDailyWorkMinutes || (q.StudyMinutes==0)!=(q.Mentor==0) ||
                   q.Mentor!=0 && (q.Mentor==p.Id || !_index.ContainsKey(q.Mentor)) ||
                   p.StoryProtected && (q.WorkMinutes!=0 || q.StudyMinutes!=0 ||
                     q.Base!=(q.Skill==x.Talent?p.Skill:0) || q.Aptitude!=q.Base))
                    throw new ArgumentException("Invalid training.");
                total+=q.StudyMinutes+q.WorkMinutes;
                if(q.Skill==x.LastLesson && q.StudyMinutes>=x.StudyMinutesToday)match=true;
            }
            if(total>(Day+1)*_civic.MaxDailyWorkMinutes || match!=(x.LastStudyDay>=0))
                throw new ArgumentException("Inconsistent training totals.");
        }

        private void LoadLessons(in LessonProof proof)
        {
            if(proof.Number==0)
            {
                foreach(var x in _identities)
                    if(x!=null && x.LastStudyDay>=0)throw new ArgumentException("Missing lesson receipt.");
                return;
            }
            if(proof.Number<0 || proof.Number>long.MaxValue/2 || !_index.TryGetValue(proof.Student,out int i))
                throw new ArgumentException("Unknown lesson.");
            var student=_identities[i];
            if(student.LastStudyDay!=proof.Day || student.LastLesson!=proof.Skill || student.StudyMinutesToday!=proof.Minutes)
                throw new ArgumentException("Invalid lesson cursor.");
            foreach(var x in student.Skills)
                if(x.Skill==proof.Skill && x.Mentor==proof.Teacher){_lastLesson=proof;return;}
            throw new ArgumentException("Incorrect teacher.");
        }
    }
}
