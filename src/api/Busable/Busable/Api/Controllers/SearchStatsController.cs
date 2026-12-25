using Busable.Business.Interfaces;
using Busable.Business.Objects;
using Microsoft.AspNetCore.Mvc;

namespace Busable.Api.Controllers
{
    [ApiController]
    public class SearchStatsController : ControllerBase
    {
        private readonly ISearchStatsService _service;
        private readonly ILogger<SearchStatsController> _logger;

        public SearchStatsController(ISearchStatsService service, ILogger<SearchStatsController> logger)
        {
            _service = service ?? throw new ArgumentNullException(nameof(service));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _logger.LogInformation("SearchStatsController initialized");
        }

        /// <summary>
        /// Get the total number of searches made on Busable, shown on the home page.
        /// </summary>
        /// <remarks>
        /// A search is a call to bus-stops/nearest-stops without uniqueOnly.
        /// </remarks>

        [HttpGet]
        [Route("stats/searches")]
        public async Task<ActionResult<SearchStatsResponse>> GetSearchStats()
        {
            var response = await _service.GetSearchStatsAsync();
            _logger.LogInformation("GetSearchStats completed. Total searches: {Count}", response.TotalSearches);
            return Ok(response);
        }
    }
}
