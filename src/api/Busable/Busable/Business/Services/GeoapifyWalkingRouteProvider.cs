using System.Globalization;
using System.Text.Json;
using Busable.Business.Interfaces;
using Busable.Business.Objects;

namespace Busable.Business.Services
{
    /// <summary>
    /// Walking routes from Geoapify's Routing API (https://apidocs.geoapify.com/docs/routing/).
    /// </summary>
    public class GeoapifyWalkingRouteProvider : IWalkingRouteProvider
    {
        private readonly HttpClient _httpClient;
        private readonly string? _apiKey;

        public GeoapifyWalkingRouteProvider(HttpClient httpClient, IConfiguration configuration)
        {
            _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
            _apiKey = configuration["Geoapify:ApiKey"];
        }

        public async Task<WalkingRoute?> GetRouteAsync(WalkingRouteRequest request, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(_apiKey))
            {
                throw new WalkingRouteUnavailableException("Geoapify:ApiKey is not set.");
            }

            // Geoapify wants latitude first here, but answers with longitude first (GeoJSON)
            var waypoints = string.Create(CultureInfo.InvariantCulture,
                $"{request.FromLatitude},{request.FromLongitude}|{request.ToLatitude},{request.ToLongitude}");
            var url = $"v1/routing?waypoints={Uri.EscapeDataString(waypoints)}&mode=walk&apiKey={Uri.EscapeDataString(_apiKey)}";

            try
            {
                using var response = await _httpClient.GetAsync(url, cancellationToken);
                if (!response.IsSuccessStatusCode)
                {
                    throw new WalkingRouteUnavailableException($"Geoapify answered {(int)response.StatusCode}.");
                }

                await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
                using var json = await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken);
                return Parse(json.RootElement);
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                throw new WalkingRouteUnavailableException("Geoapify timed out.", ex);
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or KeyNotFoundException or InvalidOperationException)
            {
                throw new WalkingRouteUnavailableException("Geoapify could not be reached or sent an unexpected answer.", ex);
            }
        }

        private static WalkingRoute? Parse(JsonElement root)
        {
            var features = root.GetProperty("features");
            if (features.GetArrayLength() == 0)
            {
                return null;
            }

            var properties = features[0].GetProperty("properties");
            return new WalkingRoute
            {
                DistanceM = properties.GetProperty("distance").GetDouble(),
                TimeSec = properties.GetProperty("time").GetDouble(),
                // A MultiLineString: one line per pair of waypoints
                Path = features[0].GetProperty("geometry").GetProperty("coordinates").EnumerateArray()
                    .SelectMany(line => line.EnumerateArray())
                    .Select(point => new[] { point[0].GetDouble(), point[1].GetDouble() })
                    .ToList()
            };
        }
    }
}
