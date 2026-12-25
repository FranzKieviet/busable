using Busable.Business.Interfaces;
using Busable.Business.Objects;
using Microsoft.Extensions.Caching.Memory;

namespace Busable.Business.Services
{
    /// <summary>
    /// Remembers walking routes, since the same address and stop are often asked for again and each lookup
    /// uses the routing service's quota. Failures aren't remembered.
    /// </summary>
    public class CachedWalkingRouteProvider : IWalkingRouteProvider
    {
        private static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);

        private readonly IWalkingRouteProvider _inner;
        private readonly IMemoryCache _cache;

        public CachedWalkingRouteProvider(IWalkingRouteProvider inner, IMemoryCache cache)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        }

        public async Task<WalkingRoute?> GetRouteAsync(WalkingRouteRequest request, CancellationToken cancellationToken = default)
        {
            // 5 decimals is about a meter
            static double Round(double degrees) => Math.Round(degrees, 5);
            var key = (nameof(WalkingRoute), Round(request.FromLatitude), Round(request.FromLongitude), Round(request.ToLatitude), Round(request.ToLongitude));

            if (_cache.TryGetValue(key, out WalkingRoute? cached))
            {
                return cached;
            }

            var route = await _inner.GetRouteAsync(request, cancellationToken);
            // Each entry counts as 1 toward the cache's SizeLimit
            _cache.Set(key, route, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = Lifetime, Size = 1 });
            return route;
        }
    }
}
