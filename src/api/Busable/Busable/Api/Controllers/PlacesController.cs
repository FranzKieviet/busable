using Busable.Api.Models;
using Busable.Business.Interfaces;
using Busable.Business.Objects;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using System.ComponentModel.DataAnnotations;

namespace Busable.Api.Controllers
{
    [ApiController]
    public class PlacesController : ControllerBase
    {

        private readonly IPlacesService _service;
        private readonly ILogger<PlacesController> _logger;

        public PlacesController(IPlacesService service, ILogger<PlacesController> logger)
        {
            _service = service ?? throw new ArgumentNullException(nameof(service));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _logger.LogInformation("PlacesController initialized");
        }

        /// <summary>
        /// Get the places nearest a location, sorted by distance.
        /// </summary>
        /// <param name="longitude">Longitude in decimal degrees; must be in California.</param>
        /// <param name="latitude">Latitude in decimal degrees; must be in California.</param>
        /// <param name="distance">Search radius in meters, 1 to 5000. 0 or omitted uses 500.</param>
        [HttpGet]
        [Route("places/nearest")]
        [ProducesResponseType<NearestPlacesResponse>(StatusCodes.Status200OK)]
        [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status400BadRequest)]
        public async Task<ActionResult<NearestPlacesResponse>> SearchNearestPlaces([FromQuery] double longitude, [FromQuery] double latitude, [FromQuery] int distance)
        {
            var nearestPlaceRequest = new Origin
            {
                Longitude = longitude,
                Latitude = latitude,
                MaxDistanceM = distance
            };

            // Explicitly run data annotations validation since the request is created manually
            var validationResults = new List<ValidationResult>();
            var context = new ValidationContext(nearestPlaceRequest);
            if (!Validator.TryValidateObject(nearestPlaceRequest, context, validationResults, validateAllProperties: true))
            {
                _logger.LogWarning("Validation failed for SearchNearestPlaces request: {@Request} - Errors: {@Errors}", nearestPlaceRequest, validationResults.Select(r => r.ErrorMessage));
                // Return 400 with validation error messages
                var errors = validationResults.Select(r => new ApiError { ErrorMessage = r.ErrorMessage, Members = r.MemberNames.ToArray() }).ToList();
                return BadRequest(new ApiErrorResponse { Errors = errors });
            }

            _logger.LogInformation("SearchNearestPlaces called with {@Request}", nearestPlaceRequest);
            var response = await _service.GetNearestAsync(nearestPlaceRequest);
            _logger.LogInformation("SearchNearestPlaces completed. Returned {Count} places", response?.Places?.Count ?? 0);
            return Ok(response);
        }

        /// <summary>
        /// Get the stops downstream of a stop on a route, in route order, each with the places closest to it,
        /// sorted by popularity. Covers one stretch of travel time; nextFromMin says where the next one with stops begins.
        /// </summary>
        /// <param name="stopId">Stop the rider boards at.</param>
        /// <param name="routeId">Route the rider takes from the stop.</param>
        /// <param name="distance">Search radius in meters around each downstream stop, 1 to 1000. 0 or omitted uses 250.</param>
        /// <param name="fromMin">Only stops more than this many minutes away; 0 starts at the next stop.</param>
        /// <param name="toMin">Only stops at most this many minutes away; up to 60 more than fromMin.</param>
        [HttpGet]
        [Route("places/downstream")]
        [ProducesResponseType<DownstreamPlacesResponse>(StatusCodes.Status200OK)]
        [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status400BadRequest)]
        [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status404NotFound)]
        public async Task<ActionResult<DownstreamPlacesResponse>> GetDownstreamPlaces([FromQuery] string stopId, [FromQuery] string routeId, [FromQuery] int distance, [FromQuery] int fromMin = 0, [FromQuery] int toMin = 15)
        {
            var downstreamPlacesRequest = new DownstreamPlacesRequest
            {
                StopId = stopId,
                RouteId = routeId,
                MaxDistanceM = distance,
                FromMin = fromMin,
                ToMin = toMin
            };

            // Explicitly run data annotations validation since the request is created manually
            var validationResults = new List<ValidationResult>();
            var context = new ValidationContext(downstreamPlacesRequest);
            if (!Validator.TryValidateObject(downstreamPlacesRequest, context, validationResults, validateAllProperties: true))
            {
                _logger.LogWarning("Validation failed for GetDownstreamPlaces request: {@Request} - Errors: {@Errors}", downstreamPlacesRequest, validationResults.Select(r => r.ErrorMessage));
                // Return 400 with validation error messages
                var errors = validationResults.Select(r => new ApiError { ErrorMessage = r.ErrorMessage, Members = r.MemberNames.ToArray() }).ToList();
                return BadRequest(new ApiErrorResponse { Errors = errors });
            }

            _logger.LogInformation("GetDownstreamPlaces called with {@Request}", downstreamPlacesRequest);
            var response = await _service.GetDownstreamPlacesAsync(downstreamPlacesRequest);
            if (response == null)
            {
                return NotFound(new ApiErrorResponse { Errors = { new ApiError { ErrorMessage = $"Route '{routeId}' was not found." } } });
            }

            _logger.LogInformation("GetDownstreamPlaces completed. Returned {Count} downstream stops", response.Stops.Count);
            return Ok(response);
        }
    }
}
