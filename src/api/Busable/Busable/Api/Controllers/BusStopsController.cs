using Busable.Api.Models;
using Busable.Business.Interfaces;
using Busable.Business.Objects;
using Microsoft.AspNetCore.Mvc;
using System.ComponentModel.DataAnnotations;

namespace Busable.Api.Controllers
{
    [ApiController]
    public class BusStopsController : ControllerBase
    {

        private readonly IBusStopsService _service;
        private readonly ISearchStatsService _searchStatsService;
        private readonly ILogger<BusStopsController> _logger;

        public BusStopsController(IBusStopsService service, ISearchStatsService searchStatsService, ILogger<BusStopsController> logger)
        {
            _service = service ?? throw new ArgumentNullException(nameof(service));
            _searchStatsService = searchStatsService ?? throw new ArgumentNullException(nameof(searchStatsService));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _logger.LogInformation("BusStopsController initialized");
        }

        /// <summary>
        /// Get the bus stops nearest a location, sorted by distance.
        /// </summary>
        /// <remarks>
        /// Each stop's noPlaces says whether its routes reach no places at all (null if the stop has no routes, or with uniqueOnly).
        /// If uniqueOnly is true, only the nearest stop for each route is returned, and the response
        /// also carries uniqueRoutesList (see NearestBusStopsByLineResponse).
        /// Calls count toward the search total in stats/searches, except with uniqueOnly or countSearch=false.
        /// </remarks>
        /// <param name="longitude">Longitude in decimal degrees; must be in California.</param>
        /// <param name="latitude">Latitude in decimal degrees; must be in California.</param>
        /// <param name="distance">Search radius in meters, 1 to 5000. 0 or omitted uses 500.</param>
        /// <param name="uniqueOnly">Return only the nearest stop per route.</param>
        /// <param name="countSearch">False when repeating a search with another distance, so it isn't counted twice.</param>
        [HttpGet]
        [Route("bus-stops/nearest-stops")]
        [ProducesResponseType<NearestBusStopsByLineResponse>(StatusCodes.Status200OK)]
        [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status400BadRequest)]
        public async Task<ActionResult<NearestBusStopsResponse>> GetNearestBusStops([FromQuery] double longitude, [FromQuery] double latitude, [FromQuery] int distance, [FromQuery] bool uniqueOnly = false, [FromQuery] bool countSearch = true)
        {
            var nearestBusStopsRequest = new Origin
            {
                Longitude = longitude,
                Latitude = latitude,
                MaxDistanceM = distance
            };

            // Explicitly run data annotations validation since the request is created manually
            var validationResults = new List<ValidationResult>();
            var context = new ValidationContext(nearestBusStopsRequest);
            if (!Validator.TryValidateObject(nearestBusStopsRequest, context, validationResults, validateAllProperties: true))
            {
                _logger.LogWarning("Validation failed for GetNearestBusStops request: {@Request} - Errors: {@Errors}", nearestBusStopsRequest, validationResults.Select(r => r.ErrorMessage));
                // Return 400 with validation error messages
                var errors = validationResults.Select(r => new ApiError { ErrorMessage = r.ErrorMessage, Members = r.MemberNames.ToArray() }).ToList();
                return BadRequest(new ApiErrorResponse { Errors = errors });
            }

            _logger.LogInformation("GetNearestBusStops called with {@Request}, uniqueOnly: {UniqueOnly}", nearestBusStopsRequest, uniqueOnly);
            NearestBusStopsResponse response = uniqueOnly
                ? await _service.GetNearestByLineAsync(nearestBusStopsRequest)
                : await _service.GetNearestAsync(nearestBusStopsRequest);
            _logger.LogInformation("GetNearestBusStops completed. Returned {Count} stops", response?.BusStops?.Count ?? 0);

            // A uniqueOnly call re-runs the same search with the "one stop per line" filter, so it is not a new search.
            // Awaited rather than fire-and-forget: Lambda can freeze the process as soon as the response is sent
            if (!uniqueOnly && countSearch)
            {
                await _searchStatsService.RecordSearchAsync();
            }
            return Ok(response);
        }

        /// <summary>
        /// Get, for each route serving the stops near a location, the stops downstream of the nearest stop.
        /// </summary>
        /// <param name="longitude">Longitude in decimal degrees; must be in California.</param>
        /// <param name="latitude">Latitude in decimal degrees; must be in California.</param>
        /// <param name="distance">Search radius in meters, 1 to 5000. 0 or omitted uses 500.</param>
        [HttpGet]
        [Route("bus-stops/downstream-stops-by-line")]
        [ProducesResponseType<DownstreamRouteResponse>(StatusCodes.Status200OK)]
        [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status400BadRequest)]
        public async Task<ActionResult<DownstreamRouteResponse>> GetDownstreamBusStopsByLine([FromQuery] double longitude, [FromQuery] double latitude, [FromQuery] int distance)
        {

            var nearestBusStopsRequest = new Origin
            {
                Longitude = longitude,
                Latitude = latitude,
                MaxDistanceM = distance
            };

            // Explicitly run data annotations validation since the request is created manually
            var validationResults = new List<ValidationResult>();
            var context = new ValidationContext(nearestBusStopsRequest);
            if (!Validator.TryValidateObject(nearestBusStopsRequest, context, validationResults, validateAllProperties: true))
            {
                _logger.LogWarning("Validation failed for GetDownstreamBusStopsByLine request: {@Request} - Errors: {@Errors}", nearestBusStopsRequest, validationResults.Select(r => r.ErrorMessage));
                // Return 400 with validation error messages
                var errors = validationResults.Select(r => new ApiError { ErrorMessage = r.ErrorMessage, Members = r.MemberNames.ToArray() }).ToList();
                return BadRequest(new ApiErrorResponse { Errors = errors });
            }

            _logger.LogInformation("GetDownstreamBusStopsByLine called with {@Request}", nearestBusStopsRequest);
            var response = await _service.GetDownstreamBusStops(nearestBusStopsRequest);
            _logger.LogInformation("GetDownstreamBusStopsByLine completed. Routes found: {RoutesCount}", response?.DownstreamStops?.Count ?? 0);
            return Ok(response);
        }
    }
}
