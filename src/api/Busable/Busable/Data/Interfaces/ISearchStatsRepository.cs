namespace Busable.Data.Interfaces
{
    public interface ISearchStatsRepository
    {
        /// <summary>
        /// Adds one to the total search count and returns the new total.
        /// </summary>
        Task<long> IncrementSearchCountAsync();

        /// <summary>
        /// Returns the total number of searches made, or 0 if none have been recorded yet.
        /// </summary>
        Task<long> GetSearchCountAsync();
    }
}
