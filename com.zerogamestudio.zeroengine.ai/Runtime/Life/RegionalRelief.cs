using System;

namespace ZeroEngine.AI.Life
{
    /// <summary>Redistribute only authorized, unused daily limits. Does not create money, reserve
    /// a meal, move inventory or turn an unmet need into a successful purchase.</summary>
    public static class RegionalRelief
    {
        public static long Allocate(int[] limits,int[] needs,int sharePercent)
        {
            if(limits==null || needs==null || ReferenceEquals(limits,needs) || limits.Length!=needs.Length ||
               limits.Length>256 || (uint)sharePercent>100)throw new ArgumentException("Invalid relief districts.");
            long unused=0,missing=0;
            for(int i=0;i<limits.Length;i++)
            {
                if(needs[i]<0 || limits[i]<0)throw new ArgumentException("Negative assistance.");
                unused+=Math.Max(0L,limits[i]-needs[i])*sharePercent/100;
                missing+=Math.Max(0,needs[i]-limits[i]);
            }
            long move=Math.Min(missing,unused);
            if(move==0)return 0;
            // Fixed order is district-ID order. Cumulative exact division conserves the last unit.
            long remaining=move,required=missing,take=move;
            for(int i=0;i<limits.Length;i++)
            {
                if(limits[i]>=needs[i])
                {
                    int available=(int)((long)(limits[i]-needs[i])*sharePercent/100);
                    int part=(int)Math.Min(take,available);
                    limits[i]-=part;
                    take-=part;
                }
                else
                {
                    int lacking=needs[i]-limits[i];
                    int part=(int)decimal.Floor((decimal)remaining*lacking/required);
                    limits[i]+=part;
                    remaining-=part;
                    required-=lacking;
                }
            }
            if(remaining!=0 || take!=0)throw new InvalidOperationException("Unbalanced assistance.");
            return move;
        }
    }
}
