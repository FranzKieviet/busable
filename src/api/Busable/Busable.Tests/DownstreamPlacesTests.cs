using System.ComponentModel.DataAnnotations;
using Busable.Business.Objects;
using Busable.Business.Services;
using Busable.Data.Interfaces;
using Busable.Data.Objects;
using Microsoft.Extensions.Logging.Abstractions;

namespace Busable.Tests
{
    public class DownstreamPlacesTests
    {
        // The origin is 10 minutes into the route; the stops after it are this many minutes from the origin
        private static Task<DownstreamPlacesResponse?> Get(int fromMin, int toMin, params int[] minutesAway) =>
            new PlacesService(new FakePlaces(), new FakeStops(minutesAway), NullLogger<PlacesService>.Instance)
                .GetDownstreamPlacesAsync(new DownstreamPlacesRequest { StopId = "origin", RouteId = "r", FromMin = fromMin, ToMin = toMin });

        [Fact]
        public async Task Each_stop_is_in_exactly_one_page()
        {
            var minutes = new[] { 0, 5, 30, 31, 60, 61, 75 };
            var seen = new List<string>();
            var pages = new List<int>();
            for (int? from = 0; from != null;)
            {
                pages.Add(from.Value);
                var page = await Get(from.Value, from.Value + 30, minutes);
                seen.AddRange(page!.Stops.Select(s => s.StopId));
                from = page.NextFromMin;
            }
            Assert.Equal(new[] { 0, 30, 60 }, pages);
            Assert.Equal(minutes.Select((_, i) => $"s{i}"), seen);
        }

        [Fact]
        public async Task Travel_time_and_stop_count_are_from_the_origin_on_later_pages()
        {
            var page = await Get(30, 60, 5, 20, 45);
            var stop = Assert.Single(page!.Stops);
            Assert.Equal(45 * 60, stop.TravelTimeSec);
            Assert.Equal(3, Assert.Single(stop.Places).StopsFromOrigin);
            Assert.Null(page.NextFromMin);
        }

        [Theory]
        [InlineData(100, 90)]
        // Exactly at the end of the 60 to 90 stretch
        [InlineData(90, 60)]
        [InlineData(91, 90)]
        public async Task Empty_stretches_are_skipped(int farStop, int expectedNext) =>
            Assert.Equal(expectedNext, (await Get(0, 30, 10, farStop))!.NextFromMin);

        [Fact]
        public void Covers_15_minutes_by_default() =>
            Assert.Equal((0, 15), (Request().FromMin, Request().ToMin));

        [Theory]
        [InlineData(0, 30, true)]
        [InlineData(60, 120, true)]
        [InlineData(-1, 30, false)]
        [InlineData(30, 30, false)]
        [InlineData(0, 61, false)]
        public void Window_is_validated(int fromMin, int toMin, bool valid)
        {
            var request = Request();
            (request.FromMin, request.ToMin) = (fromMin, toMin);
            Assert.Equal(valid, Validator.TryValidateObject(request, new ValidationContext(request), null, validateAllProperties: true));
        }

        private static DownstreamPlacesRequest Request() => new() { StopId = "origin", RouteId = "r" };

        private static double LatitudeOf(int index) => 37 + index * 0.1;

        private sealed class FakeStops(int[] minutesAway) : IBusStopsRepository
        {
            public Task<DownstreamRouteDbo> GetDownstreamStopsAsync(string targetRouteId, string originStopId, int maxTimeSec = 900) =>
                Task.FromResult(new DownstreamRouteDbo
                {
                    RouteId = targetRouteId,
                    OriginCumulativeTimeSec = 600,
                    DownstreamStops = minutesAway
                        .Select((min, i) => new OrderedStopDbo { StopId = $"s{i}", Sequence = i, TravelTimeSec = 600 + min * 60 })
                        .Where(s => s.TravelTimeSec - 600 <= maxTimeSec)
                        .ToList()
                });

            public Task<List<BusStop>> GetBusStopsByIdsAsync(IEnumerable<string> stopIds) =>
                Task.FromResult(stopIds.Select(id => new BusStop
                {
                    Id = id, Name = id, Agency = "a", Latitude = LatitudeOf(int.Parse(id[1..])), Longitude = -122, Routes = new List<RoutesServed>()
                }).ToList());

            public Task<List<BusStop?>> GetNearestBusStopAsync(double latitude, double longitude, double maxDistanceM) => throw new NotImplementedException();
            public Task<Dictionary<string, string>> GetLastStopIdsAsync(IEnumerable<string> routeIds) => throw new NotImplementedException();
            public Task<Dictionary<string, List<string>>> GetOrderedStopIdsAsync(IEnumerable<string> routeIds) => throw new NotImplementedException();
        }

        // One place at each stop
        private sealed class FakePlaces : IPlacesRepository
        {
            public Task<List<Place>> GetPlacesNearAnyAsync(IEnumerable<(double Latitude, double Longitude)> points, double maxDistanceM) =>
                Task.FromResult(points.Select(p => new Place
                {
                    Id = $"p{p.Latitude}", Name = "Place", Category = "cafe",
                    Location = new GeoLocation { Type = "Point", Coordinates = new[] { p.Longitude, p.Latitude } }
                }).ToList());

            public Task<List<Place?>> GetNearestPlacesAsync(double latitude, double longitude, double maxDistanceM) => throw new NotImplementedException();
        }
    }
}
