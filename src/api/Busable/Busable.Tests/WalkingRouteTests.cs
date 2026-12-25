using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Busable.Business.Interfaces;
using Busable.Business.Objects;
using Busable.Business.Services;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Busable.Tests
{
    public class WalkingRouteEndpointTests : IClassFixture<ApiFactory>
    {
        private const string Valid = "/walking-route?fromLatitude=37.8694&fromLongitude=-122.2681&toLatitude=37.8721&toLongitude=-122.2687";

        private readonly ApiFactory _factory;

        public WalkingRouteEndpointTests(ApiFactory factory) => _factory = factory;

        private HttpClient Client(Func<WalkingRoute?> answer, bool signedIn = true)
        {
            var client = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IWalkingRouteProvider>();
                services.AddSingleton<IWalkingRouteProvider>(new FakeWalkingRouteProvider(answer));
            })).CreateClient();
            if (signedIn)
            {
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiFactory.Token(new[] { "busable" }));
            }
            return client;
        }

        [Fact]
        public async Task Returns_the_route()
        {
            var client = Client(() => new WalkingRoute { DistanceM = 320, TimeSec = 230, Path = { new[] { -122.2681, 37.8694 } } });
            var route = await client.GetFromJsonAsync<WalkingRoute>(Valid);
            Assert.Equal(320, route!.DistanceM);
            Assert.Equal(230, route.TimeSec);
            Assert.Equal(new[] { -122.2681, 37.8694 }, Assert.Single(route.Path));
        }

        [Fact]
        public async Task Needs_a_token() =>
            Assert.Equal(HttpStatusCode.Unauthorized, (await Client(() => null, signedIn: false).GetAsync(Valid)).StatusCode);

        [Fact]
        public async Task No_route_is_404() =>
            Assert.Equal(HttpStatusCode.NotFound, (await Client(() => null).GetAsync(Valid)).StatusCode);

        [Fact]
        public async Task Provider_failure_is_503() =>
            Assert.Equal(HttpStatusCode.ServiceUnavailable,
                (await Client(() => throw new WalkingRouteUnavailableException("down")).GetAsync(Valid)).StatusCode);

        [Theory]
        [InlineData("/walking-route")]
        // New York
        [InlineData("/walking-route?fromLatitude=40.7&fromLongitude=-74&toLatitude=37.8721&toLongitude=-122.2687")]
        // Berkeley to San Francisco
        [InlineData("/walking-route?fromLatitude=37.8694&fromLongitude=-122.2681&toLatitude=37.7749&toLongitude=-122.4194")]
        public async Task Bad_requests_never_reach_the_provider(string url)
        {
            var client = Client(() => throw new InvalidOperationException("should not be called"));
            Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(url)).StatusCode);
        }
    }

    public class WalkingRouteProviderTests
    {
        private static readonly WalkingRouteRequest Request = new()
        {
            FromLatitude = 37.8694, FromLongitude = -122.2681, ToLatitude = 37.8721, ToLongitude = -122.2687
        };

        private static GeoapifyWalkingRouteProvider Geoapify(FakeHttp http, string? key = "test-key") => new(
            new HttpClient(http) { BaseAddress = new Uri("https://geoapify.test/") },
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Geoapify:ApiKey"] = key }).Build());

        [Fact]
        public async Task Sends_latitude_first_and_reads_the_answer()
        {
            var http = new FakeHttp(HttpStatusCode.OK, """
                {"features":[{"properties":{"distance":320,"time":230.5},
                 "geometry":{"type":"MultiLineString","coordinates":[[[-122.2681,37.8694],[-122.2682,37.87]],[[-122.2687,37.8721]]]}}]}
                """);
            var route = await Geoapify(http).GetRouteAsync(Request);

            var query = Uri.UnescapeDataString(http.LastUri!.Query);
            Assert.Contains("waypoints=37.8694,-122.2681|37.8721,-122.2687", query);
            Assert.Contains("mode=walk", query);
            Assert.Equal(320, route!.DistanceM);
            Assert.Equal(230.5, route.TimeSec);
            Assert.Equal(3, route.Path.Count);
            Assert.Equal(new[] { -122.2687, 37.8721 }, route.Path[2]);
        }

        [Fact]
        public async Task No_path_is_null() =>
            Assert.Null(await Geoapify(new FakeHttp(HttpStatusCode.OK, """{"features":[]}""")).GetRouteAsync(Request));

        [Theory]
        [InlineData(HttpStatusCode.Unauthorized, "{}")]
        [InlineData(HttpStatusCode.TooManyRequests, "{}")]
        [InlineData(HttpStatusCode.OK, "not json")]
        [InlineData(HttpStatusCode.OK, "{}")]
        public async Task Failures_are_unavailable(HttpStatusCode status, string body) =>
            await Assert.ThrowsAsync<WalkingRouteUnavailableException>(() => Geoapify(new FakeHttp(status, body)).GetRouteAsync(Request));

        [Fact]
        public async Task Without_a_key_nothing_is_sent()
        {
            var http = new FakeHttp(HttpStatusCode.OK, "{}");
            await Assert.ThrowsAsync<WalkingRouteUnavailableException>(() => Geoapify(http, key: "").GetRouteAsync(Request));
            Assert.Null(http.LastUri);
        }

        [Fact]
        public async Task Cache_looks_a_route_up_once_but_retries_failures()
        {
            var calls = 0;
            var provider = new CachedWalkingRouteProvider(
                new FakeWalkingRouteProvider(() => ++calls == 1 ? throw new WalkingRouteUnavailableException("down") : new WalkingRoute { DistanceM = 1 }),
                new MemoryCache(new MemoryCacheOptions { SizeLimit = 10 }));

            await Assert.ThrowsAsync<WalkingRouteUnavailableException>(() => provider.GetRouteAsync(Request));
            Assert.Equal(1, (await provider.GetRouteAsync(Request))!.DistanceM);
            Assert.Equal(1, (await provider.GetRouteAsync(Request))!.DistanceM);
            Assert.Equal(2, calls);
        }
    }

    internal sealed class FakeWalkingRouteProvider(Func<WalkingRoute?> answer) : IWalkingRouteProvider
    {
        public Task<WalkingRoute?> GetRouteAsync(WalkingRouteRequest request, CancellationToken cancellationToken = default) =>
            Task.Run(answer, cancellationToken);
    }

    internal sealed class FakeHttp(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public Uri? LastUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastUri = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }
}
