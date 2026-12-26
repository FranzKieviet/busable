using Busable.Business.Objects;
using Busable.Business.Services;
using Busable.Data.Interfaces;
using Busable.Data.Objects;
using Microsoft.Extensions.Logging.Abstractions;

namespace Busable.Tests
{
    public class NoPlacesTests
    {
        // Routes are lists of stop numbers; placesAt says how many places are at each stop (none if left out)
        private static async Task<bool?[]> Check(int[] nearby, Dictionary<string, int[]> routes, Dictionary<int, int> placesAt)
        {
            var service = new BusStopsService(new FakeStops(nearby, routes), new FakePlaces(placesAt), NullLogger<BusStopsService>.Instance);
            var response = await service.GetNearestAsync(new Origin { Latitude = 37, Longitude = -122 });
            return response.BusStops.Select(s => s!.NoPlaces).ToArray();
        }

        [Fact]
        public async Task Only_places_after_the_stop_count() =>
            Assert.Equal([false, true, true], await Check([1, 2, 3], new() { ["r"] = [1, 2, 3] }, new() { [1] = 50, [2] = 10 }));

        [Fact]
        public async Task One_place_is_enough() =>
            Assert.Equal([false], await Check([1], new() { ["r"] = [1, 2, 3] }, new() { [3] = 1 }));

        [Fact]
        public async Task Places_far_along_the_route_are_found() =>
            Assert.Equal([false], await Check([0], new() { ["r"] = Enumerable.Range(0, 100).ToArray() }, new() { [99] = 1 }));

        [Fact]
        public async Task Any_route_can_make_up_for_the_others() =>
            Assert.Equal([false, true], await Check([1, 2], new() { ["r"] = [1, 2], ["q"] = [1, 5] }, new() { [5] = 12 }));

        [Fact]
        public async Task Stops_without_routes_are_not_checked() =>
            Assert.Equal([null], await Check([1], new(), new() { [1] = 50 }));

        private static double LatitudeOf(int stop) => 37 + stop * 0.1;

        private sealed class FakeStops(int[] nearby, Dictionary<string, int[]> routes) : IBusStopsRepository
        {
            private BusStop Stop(int id) => new()
            {
                Id = $"{id}", Name = $"{id}", Latitude = LatitudeOf(id), Longitude = -122,
                Routes = routes.Where(r => r.Value.Contains(id)).Select(r => new RoutesServed { Id = r.Key }).ToList()
            };

            public Task<List<BusStop?>> GetNearestBusStopAsync(double latitude, double longitude, double maxDistanceM) =>
                Task.FromResult(nearby.Select(id => (BusStop?)Stop(id)).ToList());

            public Task<List<BusStop>> GetBusStopsByIdsAsync(IEnumerable<string> stopIds) =>
                Task.FromResult(stopIds.Select(id => Stop(int.Parse(id))).ToList());

            public Task<Dictionary<string, List<string>>> GetOrderedStopIdsAsync(IEnumerable<string> routeIds) =>
                Task.FromResult(routes.ToDictionary(r => r.Key, r => r.Value.Select(id => $"{id}").ToList()));

            public Task<Dictionary<string, string>> GetLastStopIdsAsync(IEnumerable<string> routeIds) => Task.FromResult(new Dictionary<string, string>());
            public Task<DownstreamRouteDbo> GetDownstreamStopsAsync(string targetRouteId, string originStopId, int maxTimeSec = 900) => throw new NotImplementedException();
        }

        private sealed class FakePlaces(Dictionary<int, int> placesAt) : IPlacesRepository
        {
            public Task<List<Place>> GetPlacesNearAnyAsync(IEnumerable<(double Latitude, double Longitude)> points, double maxDistanceM) =>
                Task.FromResult(points
                    .SelectMany(p => placesAt.Where(x => LatitudeOf(x.Key) == p.Latitude))
                    .SelectMany(x => Enumerable.Range(0, x.Value).Select(i => new Place
                    {
                        Id = $"{x.Key}-{i}", Name = "Place", Category = "cafe",
                        Location = new GeoLocation { Type = "Point", Coordinates = [-122, LatitudeOf(x.Key)] }
                    }))
                    .ToList());

            public Task<List<Place?>> GetNearestPlacesAsync(double latitude, double longitude, double maxDistanceM) => throw new NotImplementedException();
        }
    }
}
