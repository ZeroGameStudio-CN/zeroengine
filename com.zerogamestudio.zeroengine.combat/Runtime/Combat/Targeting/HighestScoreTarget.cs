namespace ZeroEngine.Combat
{
    /// <summary>Choose the highest-scored eligible target in enumeration order.</summary>
    public struct HighestScoreTarget<T>
    {
        public T Target { get; private set; }
        public float Score { get; private set; }
        public bool HasTarget { get; private set; }

        /// <summary>Begin with the exclusive minimum required by the current selection policy.</summary>
        public HighestScoreTarget(float minimumScore)
        {
            Target = default;
            Score = minimumScore;
            HasTarget = false;
        }

        /// <summary>Replace the current target only when this score strictly improves on it.</summary>
        public void Consider(T target, float score)
        {
            if (score > Score)
            {
                Target = target;
                Score = score;
                HasTarget = true;
            }
        }
    }
}
