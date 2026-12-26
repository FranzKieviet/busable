using Busable.Business.Interfaces;
using Busable.Business.Objects;
using Busable.Data.Interfaces;
using Busable.Data.Utilities;
using Microsoft.Extensions.Logging;

namespace Busable.Business.Services
{
    public class BusStopsService : IBusStopsService
    {
        // How far a place can be from a stop to count, the same as places/downstream uses by default
        private const int PlaceDistanceM = 250;

        private readonly IBusStopsRepository _repository;
        private readonly IPlacesRepository _placesRepository;
        private readonly ILogger<BusStopsService> _logger;

        public BusStopsService(IBusStopsRepository repository, IPlacesRepository placesRepository, ILogger<BusStopsService> logger)
        {
            _repository = repository ?? throw new ArgumentNullException(nameof(repository));
            _placesRepository = placesRepository ?? throw new ArgumentNullException(nameof(placesRepository));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _logger.LogInformation("BusStopsService initialized");
        }

        public async Task<NearestBusStopsResponse> GetNearestAsync(Origin request)
        {
            _logger.LogInformation("GetNearestAsync called with {@Request}", request);
            var stops = await _repository.GetNearestBusStopAsync(request.Latitude, request.Longitude, request.MaxDistanceM);
            _logger.LogInformation("GetNearestAsync retrieved {Count} stops", stops?.Count ?? 0);
            await Task.WhenAll(AddDestinationsAsync(stops), MarkNoPlacesAsync(stops));

            return new NearestBusStopsResponse()
            {
                BusStops = stops
            };
        }

        public async Task<NearestBusStopsByLineResponse> GetNearestByLineAsync(Origin request)
        {
            _logger.LogInformation("GetNearestByLineAsync called with {@Request}", request);
            var stops = await _repository.GetNearestBusStopAsync(request.Latitude, request.Longitude, request.MaxDistanceM);

            HashSet<string> uniqueRoutes = new HashSet<string>();
            HashSet<string> uniqueStops = new HashSet<string>();
            var filteredStops = new List<BusStop?>();

            foreach (var stop in stops)
            {
                //Since the list of stops is sorted by distance, we can just add the first stop for each unique route
                if (stop?.Routes != null)
                {
                    foreach (var route in stop.Routes)
                    {
                        if (!uniqueRoutes.Contains(route.Id))
                        {
                            uniqueRoutes.Add(route.Id);
                            if (!uniqueStops.Contains(stop.Id))
                            {
                                uniqueStops.Add(stop.Id);
                                filteredStops.Add(stop);
                            }
                        }
                    }
                }
            }

            await AddDestinationsAsync(filteredStops);

            var response = new NearestBusStopsByLineResponse()
            {
                BusStops = filteredStops,
                UniqueRoutesList = uniqueRoutes.ToList()
            };

            _logger.LogInformation("GetNearestByLineAsync completed. Filtered stops: {Count}, Unique routes: {Routes}", response.BusStops?.Count ?? 0, response.UniqueRoutesList?.Count ?? 0);

            return response;
        }

        /// <summary>Sets each route's Destination to the name of its last stop.</summary>
        private async Task AddDestinationsAsync(List<BusStop?>? stops)
        {
            var routes = stops?.SelectMany(s => s?.Routes ?? []).ToList() ?? [];
            if (routes.Count == 0)
            {
                return;
            }

            var lastStopIds = await _repository.GetLastStopIdsAsync(routes.Select(r => r.Id));
            var lastStops = await _repository.GetBusStopsByIdsAsync(lastStopIds.Values);
            var names = lastStops.ToDictionary(s => s.Id, s => s.Name);
            foreach (var route in routes)
            {
                if (lastStopIds.TryGetValue(route.Id, out var stopId) && names.TryGetValue(stopId, out var name) && name.Length > 0)
                {
                    route.Destination = name;
                }
            }
        }

        /// <summary>Sets NoPlaces on each stop that has routes.</summary>
        private async Task MarkNoPlacesAsync(List<BusStop?>? stops)
        {
            var undecided = stops?.OfType<BusStop>().Where(s => s.Routes.Count > 0).ToList() ?? [];
            if (undecided.Count == 0)
            {
                return;
            }

            var routeStops = await _repository.GetOrderedStopIdsAsync(undecided.SelectMany(s => s.Routes).Select(r => r.Id));
            var nearbyIds = undecided.Select(s => s.Id).ToHashSet();
            var lastNearby = routeStops.ToDictionary(r => r.Key, r => r.Value.FindLastIndex(nearbyIds.Contains));

            // The stops reached from a stop on each of its routes. Those past all the nearby stops come first: every
            // nearby stop on the route reaches them, so looking there usually settles all of them at once.
            var reached = undecided.ToDictionary(s => s.Id, s => s.Routes
                .Where(r => routeStops.ContainsKey(r.Id))
                .Select(r => (Ids: routeStops[r.Id], From: routeStops[r.Id].IndexOf(s.Id) + 1, Last: lastNearby[r.Id]))
                .Where(r => r.From > 0)
                .Select(r => r.Ids.Skip(r.Last + 1).Concat(r.Ids.Take(r.Last + 1).Skip(r.From).Reverse()).ToList())
                .ToList());

            // Look a few stops farther along each route every round, until a stop reaches a place or its routes end
            var placesAt = new Dictionary<string, HashSet<string>>();
            for (var step = 1; undecided.Count > 0; step *= 2)
            {
                var needed = new HashSet<string>();
                foreach (var stop in undecided)
                {
                    var routes = reached[stop.Id];
                    var reachesPlace = routes.Any(ids => ids.Any(id => placesAt.TryGetValue(id, out var places) && places.Count > 0));
                    var next = reachesPlace ? [] : routes.SelectMany(ids => ids.Where(id => !placesAt.ContainsKey(id)).Take(step)).ToList();
                    if (next.Count == 0)
                    {
                        stop.NoPlaces = !reachesPlace;
                    }
                    needed.UnionWith(next);
                }
                undecided.RemoveAll(s => s.NoPlaces != null);
                await AddPlacesAtAsync(needed, placesAt);
            }
        }

        /// <summary>Adds the ids of the places near each stop to placesAt.</summary>
        private async Task AddPlacesAtAsync(HashSet<string> stopIds, Dictionary<string, HashSet<string>> placesAt)
        {
            if (stopIds.Count == 0)
            {
                return;
            }

            var stops = await _repository.GetBusStopsByIdsAsync(stopIds);
            var places = await _placesRepository.GetPlacesNearAnyAsync(stops.Select(s => (s.Latitude, s.Longitude)), PlaceDistanceM);
            // Stops missing from the collection have no places
            foreach (var id in stopIds)
            {
                placesAt[id] = [];
            }
            foreach (var stop in stops)
            {
                placesAt[stop.Id].UnionWith(places
                    .Where(p => CoordinateCalculator.GetDistanceInMeters(stop.Latitude, stop.Longitude, p.Location.Coordinates[1], p.Location.Coordinates[0]) <= PlaceDistanceM)
                    .Select(p => p.Id));
            }
        }

        public async Task<DownstreamRouteResponse> GetDownstreamBusStops(Origin request)
        {
            _logger.LogInformation("GetDownstreamBusStops called with {@Request}", request);
            var getNearestByLineResponse = await GetNearestByLineAsync(request);
            var uniqueStops = getNearestByLineResponse.BusStops;
            var stops = await _repository.GetNearestBusStopAsync(request.Latitude, request.Longitude, request.MaxDistanceM);

            HashSet<string> routesSeen = new HashSet<string>();
            var response = new DownstreamRouteResponse();

            foreach (var stop in uniqueStops)
            {
                if (stop != null && stop.Routes != null)
                {
                    foreach (var route in stop.Routes)
                    {
                        if (!routesSeen.Contains(route.Id))
                        {
                            routesSeen.Add(route.Id);
                            var downstreamStopsDbo = await _repository.GetDownstreamStopsAsync(route.Id, stop.Id);
                            var mappedDownstream = downstreamStopsDbo?.DownstreamStops?
                                .Select(d => new OrderedStop { StopId = d.StopId, TravelTimeSec = d.TravelTimeSec })
                                .ToList() ?? new List<OrderedStop>();

                            response.DownstreamStops[route.Id] = mappedDownstream;
                            response.RouteNames[route.Id] = downstreamStopsDbo?.RouteShortName ?? route.ShortName;
                        }

                    }
                }
            }

            _logger.LogInformation("GetDownstreamBusStops completed. Routes included: {Count}", response.DownstreamStops.Count);
            return response;
        }

    }
}