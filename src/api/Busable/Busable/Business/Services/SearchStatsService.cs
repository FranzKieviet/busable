using Busable.Business.Interfaces;
using Busable.Business.Objects;
using Busable.Data.Interfaces;
using Microsoft.Extensions.Logging;

namespace Busable.Business.Services
{
    public class SearchStatsService : ISearchStatsService
    {
        private readonly ISearchStatsRepository _repository;
        private readonly ILogger<SearchStatsService> _logger;

        public SearchStatsService(ISearchStatsRepository repository, ILogger<SearchStatsService> logger)
        {
            _repository = repository ?? throw new ArgumentNullException(nameof(repository));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _logger.LogInformation("SearchStatsService initialized");
        }

        public async Task RecordSearchAsync()
        {
            try
            {
                await _repository.IncrementSearchCountAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "RecordSearchAsync failed to count a search");
            }
        }

        public async Task<SearchStatsResponse> GetSearchStatsAsync()
        {
            _logger.LogInformation("GetSearchStatsAsync called");
            var count = await _repository.GetSearchCountAsync();
            return new SearchStatsResponse
            {
                TotalSearches = count
            };
        }
    }
}
