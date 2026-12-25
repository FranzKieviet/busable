using Busable.Business.Objects;

namespace Busable.Business.Interfaces
{
    /// <summary>
    /// Finds walking routes; implemented by an outside routing service.
    /// </summary>
    public interface IWalkingRouteProvider
    {
        /// <summary>
        /// Get the walk between two points, or null if there is no way to walk it.
        /// Throws <see cref="WalkingRouteUnavailableException"/> if the routing service can't be used.
        /// </summary>
        Task<WalkingRoute?> GetRouteAsync(WalkingRouteRequest request, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// The routing service failed, timed out or isn't configured.
    /// </summary>
    public class WalkingRouteUnavailableException : Exception
    {
        public WalkingRouteUnavailableException(string message, Exception? innerException = null) : base(message, innerException) { }
    }
}
