using Busable.Business.Objects;

namespace Busable.Business.Interfaces
{
    public enum StartLoadOutcome
    {
        /// <summary>The run was recorded as queued and the dataloader was started.</summary>
        Started,
        /// <summary>The agency is not in agencies.json.</summary>
        UnknownAgency,
        /// <summary>The agency already has a load queued or running.</summary>
        AlreadyLoading,
        /// <summary>The run was recorded but the dataloader could not be started; the run is marked failed.</summary>
        InvokeFailed,
    }

    public sealed record StartLoadResult(StartLoadOutcome Outcome, LoadRun? Run, string? Error = null);

    /// <summary>
    /// Starts agency loads and reports their status from the load_runs collection.
    /// </summary>
    public interface ILoadRunsService
    {
        Task<StartLoadResult> StartAsync(string? agency, string requestedBy, CancellationToken cancellationToken = default);

        /// <summary>The run, or null if there is none with this id. A run whose lease lapsed is reported (and saved) as failed.</summary>
        Task<LoadRun?> GetAsync(string loadId);
    }
}
