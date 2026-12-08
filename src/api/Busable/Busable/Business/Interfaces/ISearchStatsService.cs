using Busable.Business.Objects;

namespace Busable.Business.Interfaces
{
    /// <summary>
    /// Service responsible for tracking how many searches have been made on Busable.
    /// </summary>
    public interface ISearchStatsService
    {
        /// <summary>
        /// Count one search. Never throws: a failure to count must not fail the search itself.
        /// </summary>
        Task RecordSearchAsync();

        /// <summary>
        /// Get the total number of searches made.
        /// </summary>
        Task<SearchStatsResponse> GetSearchStatsAsync();
    }
}
