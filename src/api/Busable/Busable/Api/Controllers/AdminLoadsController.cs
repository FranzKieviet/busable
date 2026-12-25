using Busable.Api.Auth;
using Busable.Api.Models;
using Busable.Business.Interfaces;
using Busable.Business.Objects;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Busable.Api.Controllers
{
    /// <summary>
    /// Loading an agency's GTFS data. Admins only (the AdminOnly policy, see Api/Auth/AdminAuthorization.cs).
    /// </summary>
    [ApiController]
    [Authorize(Policy = AdminAuthorization.Policy)]
    public class AdminLoadsController : ControllerBase
    {
        private readonly ILoadRunsService _service;
        private readonly ILogger<AdminLoadsController> _logger;

        public AdminLoadsController(ILoadRunsService service, ILogger<AdminLoadsController> logger)
        {
            _service = service ?? throw new ArgumentNullException(nameof(service));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        /// <summary>
        /// Start loading an agency's GTFS feed. Returns at once; poll GET admin/loads/{loadId} for the result.
        /// </summary>
        /// <remarks>
        /// The agency must be one listed in agencies.json; its feed is downloaded from the URL listed there.
        /// While the load runs, the agency's current data stays live. It is replaced only if the load succeeds.
        /// </remarks>
        /// <response code="202">The load is queued.</response>
        /// <response code="400">The agency is missing or not in agencies.json.</response>
        /// <response code="409">The agency already has a load queued or running.</response>
        /// <response code="503">The dataloader could not be started; the load is recorded as failed.</response>
        [HttpPost]
        [Route("admin/loads")]
        [ProducesResponseType<LoadRun>(StatusCodes.Status202Accepted)]
        [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status400BadRequest)]
        [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status409Conflict)]
        [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status503ServiceUnavailable)]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(StatusCodes.Status403Forbidden)]
        public async Task<ActionResult<LoadRun>> StartLoad([FromBody] StartLoadRequest request)
        {
            var requestedBy = User.Identity?.Name ?? "unknown";
            _logger.LogInformation("StartLoad called by {User} for agency {Agency}", requestedBy, request.Agency);

            // Not tied to the request: once the run is recorded, a client hanging up must not cancel starting it
            var result = await _service.StartAsync(request.Agency, requestedBy, CancellationToken.None);
            switch (result.Outcome)
            {
                case StartLoadOutcome.Started:
                    return AcceptedAtAction(nameof(GetLoad), new { loadId = result.Run!.LoadId }, result.Run);

                case StartLoadOutcome.UnknownAgency:
                    return BadRequest(Error($"Unknown agency '{request.Agency}'. Use an id from agencies.json, e.g. \"ac-transit\".", nameof(StartLoadRequest.Agency)));

                case StartLoadOutcome.AlreadyLoading:
                    var running = result.Run is null ? "" : $" (load {result.Run.LoadId}, {result.Run.Status})";
                    return Conflict(Error($"Agency '{request.Agency}' is already loading{running}."));

                default:
                    return StatusCode(StatusCodes.Status503ServiceUnavailable, Error(result.Error ?? "Could not start the dataloader."));
            }
        }

        /// <summary>
        /// Get the status of a load: queued, running, succeeded or failed, with counts, times and any error.
        /// </summary>
        /// <response code="200">The load.</response>
        /// <response code="404">There is no load with this id.</response>
        [HttpGet]
        [Route("admin/loads/{loadId}")]
        [ProducesResponseType<LoadRun>(StatusCodes.Status200OK)]
        [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status404NotFound)]
        [ProducesResponseType(StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(StatusCodes.Status403Forbidden)]
        public async Task<ActionResult<LoadRun>> GetLoad([FromRoute] string loadId)
        {
            var run = await _service.GetAsync(loadId);
            if (run is null)
            {
                return NotFound(Error($"Load '{loadId}' was not found."));
            }
            return Ok(run);
        }

        private static ApiErrorResponse Error(string message, params string[] members) =>
            new() { Errors = { new ApiError { ErrorMessage = message, Members = members } } };
    }
}
