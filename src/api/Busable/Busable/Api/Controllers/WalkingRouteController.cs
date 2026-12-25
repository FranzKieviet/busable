using Busable.Api.Models;
using Busable.Business.Interfaces;
using Busable.Business.Objects;
using Microsoft.AspNetCore.Mvc;
using System.ComponentModel.DataAnnotations;

namespace Busable.Api.Controllers
{
    [ApiController]
    public class WalkingRouteController : ControllerBase
    {
        private readonly IWalkingRouteProvider _provider;
        private readonly ILogger<WalkingRouteController> _logger;

        public WalkingRouteController(IWalkingRouteProvider provider, ILogger<WalkingRouteController> logger)
        {
            _provider = provider ?? throw new ArgumentNullException(nameof(provider));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        /// <summary>
        /// Get the walk between two points, following streets and footpaths.
        /// </summary>
        /// <param name="fromLatitude">Start latitude in decimal degrees; must be in California.</param>
        /// <param name="fromLongitude">Start longitude in decimal degrees; must be in California.</param>
        /// <param name="toLatitude">Destination latitude; must be within 5000 meters of the start.</param>
        /// <param name="toLongitude">Destination longitude; must be within 5000 meters of the start.</param>
        /// <param name="cancellationToken">Cancels the lookup when the caller disconnects.</param>
        [HttpGet]
        [Route("walking-route")]
        [ProducesResponseType<WalkingRoute>(StatusCodes.Status200OK)]
        [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status400BadRequest)]
        [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status404NotFound)]
        [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status503ServiceUnavailable)]
        public async Task<ActionResult<WalkingRoute>> GetWalkingRoute(
            [FromQuery] double fromLatitude,
            [FromQuery] double fromLongitude,
            [FromQuery] double toLatitude,
            [FromQuery] double toLongitude,
            CancellationToken cancellationToken)
        {
            var request = new WalkingRouteRequest
            {
                FromLatitude = fromLatitude,
                FromLongitude = fromLongitude,
                ToLatitude = toLatitude,
                ToLongitude = toLongitude
            };

            // Explicitly run data annotations validation since the request is created manually
            var validationResults = new List<ValidationResult>();
            if (!Validator.TryValidateObject(request, new ValidationContext(request), validationResults, validateAllProperties: true))
            {
                var errors = validationResults.Select(r => new ApiError { ErrorMessage = r.ErrorMessage, Members = r.MemberNames.ToArray() }).ToList();
                return BadRequest(new ApiErrorResponse { Errors = errors });
            }

            try
            {
                var route = await _provider.GetRouteAsync(request, cancellationToken);
                return route == null ? NotFound(Error("No walking route was found.")) : Ok(route);
            }
            catch (WalkingRouteUnavailableException ex)
            {
                _logger.LogWarning(ex, "Walking route unavailable");
                return StatusCode(StatusCodes.Status503ServiceUnavailable, Error("Walking routes are unavailable right now."));
            }
        }

        private static ApiErrorResponse Error(string message) => new() { Errors = { new ApiError { ErrorMessage = message } } };
    }
}
