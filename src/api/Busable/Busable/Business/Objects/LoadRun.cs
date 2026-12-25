using System.Text.Json.Serialization;

namespace Busable.Business.Objects
{
    /// <summary>
    /// One agency load, from the load_runs collection.
    /// </summary>
    public class LoadRun
    {
        /// <summary>Id of the load; GET admin/loads/{loadId} returns its status.</summary>
        public string LoadId { get; init; } = string.Empty;

        public string Agency { get; init; } = string.Empty;

        /// <summary>queued, running, succeeded or failed.</summary>
        public string Status { get; init; } = string.Empty;

        public DateTime RequestedAt { get; init; }

        public DateTime? StartedAt { get; init; }

        public DateTime? FinishedAt { get; init; }

        /// <summary>Documents loaded into each collection (stops, routes, ...); set once the load succeeds.</summary>
        public Dictionary<string, long> Counts { get; init; } = new();

        /// <summary>Problems that did not stop the load, e.g. an expired feed.</summary>
        public List<string> Warnings { get; init; } = new();

        /// <summary>Why the load failed; null unless status is failed.</summary>
        public string? Error { get; init; }

        /// <summary>While queued or running: when the load is given up on if the dataloader stops reporting progress.</summary>
        public DateTime? LeaseExpiresAt { get; init; }

        [JsonIgnore]
        public bool IsInProgress => Status is LoadRunStatus.Queued or LoadRunStatus.Running;
    }

    public static class LoadRunStatus
    {
        public const string Queued = "queued";
        public const string Running = "running";
        public const string Succeeded = "succeeded";
        public const string Failed = "failed";
    }

    /// <summary>
    /// Body of POST admin/loads.
    /// </summary>
    public class StartLoadRequest
    {
        /// <summary>Agency to load: an id from agencies.json, e.g. "ac-transit".</summary>
        public string? Agency { get; init; }
    }
}
