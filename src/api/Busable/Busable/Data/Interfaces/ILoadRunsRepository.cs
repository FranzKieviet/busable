using Busable.Business.Objects;

namespace Busable.Data.Interfaces
{
    public interface ILoadRunsRepository
    {
        /// <summary>
        /// Records a new queued run. Returns false, without inserting, if the agency already has a run in progress.
        /// </summary>
        Task<bool> TryInsertQueuedAsync(string loadId, string agency, string requestedBy, DateTime now, DateTime leaseExpiresAt);

        Task<LoadRun?> GetAsync(string loadId);

        /// <summary>The agency's run that is queued or running, if any.</summary>
        Task<LoadRun?> GetInProgressAsync(string agency);

        /// <summary>
        /// Marks failed every in-progress run of the agency whose lease lapsed before now (it crashed or timed out
        /// without recording a result). Returns how many were marked.
        /// </summary>
        Task<long> FailLapsedAsync(string agency, DateTime now);

        /// <summary>Marks a run failed if it is still in progress.</summary>
        Task FailAsync(string loadId, string error, DateTime now);
    }
}
