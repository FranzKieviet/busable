using Busable.Business.Objects;
using Busable.Data.Objects;

namespace Busable.Data.Interfaces
{
    public interface IBusStopsRepository
    {
        Task<List<BusStop?>> GetNearestBusStopAsync(double latitude, double longitude, double maxDistanceM);
        Task<DownstreamRouteDbo> GetDownstreamStopsAsync(string targetRouteId, string originStopId);
        Task<List<BusStop>> GetBusStopsByIdsAsync(IEnumerable<string> stopIds);
        Task<Dictionary<string, string>> GetLastStopIdsAsync(IEnumerable<string> routeIds);
    }
}
