using Busable.Business.Objects;
using Busable.Data.Objects;

namespace Busable.Data.Interfaces
{
    public interface IBusStopsRepository
    {
        Task<List<BusStop?>> GetNearestBusStopAsync(double latitude, double longitude, double maxDistanceM);
        /// <summary>The stops after a stop on a route, up to maxTimeSec of travel time away. 15 minutes by default.</summary>
        Task<DownstreamRouteDbo> GetDownstreamStopsAsync(string targetRouteId, string originStopId, int maxTimeSec = 900);
        Task<List<BusStop>> GetBusStopsByIdsAsync(IEnumerable<string> stopIds);
        Task<Dictionary<string, string>> GetLastStopIdsAsync(IEnumerable<string> routeIds);
        /// <summary>The ids of each route's stops in order, by route id.</summary>
        Task<Dictionary<string, List<string>>> GetOrderedStopIdsAsync(IEnumerable<string> routeIds);
    }
}
