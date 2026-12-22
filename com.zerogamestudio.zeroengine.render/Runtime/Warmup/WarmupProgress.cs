namespace ZeroEngine.Render.Warmup
{
    /// <summary>
    /// Explicit lifecycle status of an optional captured ShaderVariantCollection.
    /// Failure is a distinct terminal state so consumers never mistake a failed load/step for a warmed collection.
    /// </summary>
    public enum WarmupCollectionStatus
    {
        NotQueued = 0,
        Loading = 1,
        Warming = 2,
        Completed = 3,
        Failed = 4
    }

    public readonly struct WarmupProgress
    {
        public WarmupProgress(
            bool bootWarmupQueued,
            bool bootGraphicsDrained,
            bool isBootGraphicsPending,
            int pendingAsyncBootLoads,
            int bootPendingJobCount,
            int runtimePendingJobCount,
            int warmedJobCount,
            int failedJobCount,
            int warmedSvcBatchCount,
            WarmupCollectionStatus collectionStatus)
        {
            BootWarmupQueued = bootWarmupQueued;
            BootGraphicsDrained = bootGraphicsDrained;
            IsBootGraphicsPending = isBootGraphicsPending;
            PendingAsyncBootLoads = pendingAsyncBootLoads;
            BootPendingJobCount = bootPendingJobCount;
            RuntimePendingJobCount = runtimePendingJobCount;
            WarmedJobCount = warmedJobCount;
            FailedJobCount = failedJobCount;
            WarmedSvcBatchCount = warmedSvcBatchCount;
            CollectionStatus = collectionStatus;
        }

        public bool BootWarmupQueued { get; }
        public bool BootGraphicsDrained { get; }
        public bool IsBootGraphicsPending { get; }
        public int PendingAsyncBootLoads { get; }
        public int BootPendingJobCount { get; }
        public int RuntimePendingJobCount { get; }
        public int PendingJobCount => BootPendingJobCount + RuntimePendingJobCount;
        public int WarmedJobCount { get; }
        public int FailedJobCount { get; }
        public int WarmedSvcBatchCount { get; }
        public WarmupCollectionStatus CollectionStatus { get; }
        public bool IsCollectionTerminal =>
            CollectionStatus == WarmupCollectionStatus.NotQueued ||
            CollectionStatus == WarmupCollectionStatus.Completed ||
            CollectionStatus == WarmupCollectionStatus.Failed;
    }
}
