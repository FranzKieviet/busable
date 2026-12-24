using System.Net;
using System.Text;
using System.Text.Json;
using Amazon.Lambda;
using Amazon.Lambda.Model;
using Busable.Business.Interfaces;
using Busable.Data.Interfaces;

namespace Busable.Business.Services
{
    /// <summary>
    /// The event the dataloader Lambda handles for an agency load (dataloaders/main.py).
    /// </summary>
    internal static class AgencyLoadEvent
    {
        public static string Json(string agency, string loadId) =>
            JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["action"] = "load_agency",
                ["agency"] = agency,
                ["load_id"] = loadId,
            });
    }

    /// <summary>
    /// Invokes the dataloader Lambda asynchronously (InvocationType Event): Lambda queues the event and returns 202
    /// at once, then runs the load for up to 15 minutes. Terraform turns off Lambda's automatic retries for it.
    /// </summary>
    public sealed class LambdaDataloaderInvoker : IDataloaderInvoker
    {
        private readonly IAmazonLambda _lambda;
        private readonly string _functionName;
        private readonly ILogger<LambdaDataloaderInvoker> _logger;

        public LambdaDataloaderInvoker(IAmazonLambda lambda, string functionName, ILogger<LambdaDataloaderInvoker> logger)
        {
            _lambda = lambda ?? throw new ArgumentNullException(nameof(lambda));
            _functionName = string.IsNullOrWhiteSpace(functionName) ? throw new ArgumentException("Dataloader function name is required.", nameof(functionName)) : functionName;
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        public async Task StartAgencyLoadAsync(string agency, string loadId, CancellationToken cancellationToken = default)
        {
            var response = await _lambda.InvokeAsync(new InvokeRequest
            {
                FunctionName = _functionName,
                InvocationType = InvocationType.Event,
                Payload = AgencyLoadEvent.Json(agency, loadId),
            }, cancellationToken);

            if (response.StatusCode != (int)HttpStatusCode.Accepted)
            {
                throw new InvalidOperationException($"Lambda did not accept the load (status {response.StatusCode}).");
            }
            _logger.LogInformation("Queued load {LoadId} for {Agency} on {Function}", loadId, agency, _functionName);
        }
    }

    /// <summary>
    /// Used when no dataloader is configured (e.g. the API run locally outside Development): every load fails to start.
    /// </summary>
    public sealed class UnconfiguredDataloaderInvoker : IDataloaderInvoker
    {
        public Task StartAgencyLoadAsync(string agency, string loadId, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("No dataloader is configured: set DATALOADER_FUNCTION_NAME, or Dataloader:LocalInvokeUrl in Development.");
    }

    /// <summary>
    /// Development only: posts the same event to a dataloader running locally, e.g. the dataloader image in
    /// scripts/docker-compose.yml, whose Lambda runtime emulator serves the Lambda invoke URL on port 9000.
    /// </summary>
    /// <remarks>
    /// The emulator only answers once the load has finished, so the request is sent in the background and not awaited,
    /// as Lambda's asynchronous invoke would. That is fine on a local machine, but not on Lambda, which can freeze the
    /// process as soon as the response is sent; Program.cs only uses this class in Development outside Lambda.
    ///
    /// Unlike Lambda, the emulator runs one invocation at a time and crashes if a second arrives while one is running,
    /// so loads are sent to it one after another. If one can't be delivered, its run is marked failed straight away.
    /// </remarks>
    public sealed class LocalHttpDataloaderInvoker : IDataloaderInvoker
    {
        private readonly HttpClient _http;
        private readonly Uri _invokeUrl;
        private readonly ILoadRunsRepository _runs;
        private readonly TimeProvider _clock;
        private readonly ILogger<LocalHttpDataloaderInvoker> _logger;
        private readonly SemaphoreSlim _oneAtATime = new(1, 1);

        public LocalHttpDataloaderInvoker(HttpClient http, Uri invokeUrl, ILoadRunsRepository runs, TimeProvider clock, ILogger<LocalHttpDataloaderInvoker> logger)
        {
            _http = http ?? throw new ArgumentNullException(nameof(http));
            _invokeUrl = invokeUrl ?? throw new ArgumentNullException(nameof(invokeUrl));
            _runs = runs ?? throw new ArgumentNullException(nameof(runs));
            _clock = clock ?? throw new ArgumentNullException(nameof(clock));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        public async Task StartAgencyLoadAsync(string agency, string loadId, CancellationToken cancellationToken = default)
        {
            // Fail now, rather than when the run's lease lapses, if nothing is listening. Any HTTP answer will do.
            try
            {
                using var probe = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                using var _ = await _http.GetAsync(new Uri(_invokeUrl, "/"), probe.Token);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                throw new InvalidOperationException($"The local dataloader at {_invokeUrl.GetLeftPart(UriPartial.Authority)} is not reachable. Start it with scripts/docker-compose.yml.", ex);
            }

            var body = new StringContent(AgencyLoadEvent.Json(agency, loadId), Encoding.UTF8, "application/json");
            _ = Task.Run(async () =>
            {
                await _oneAtATime.WaitAsync();
                try
                {
                    using var response = await _http.PostAsync(_invokeUrl, body);
                    var text = await response.Content.ReadAsStringAsync();
                    _logger.LogInformation("Local dataloader finished load {LoadId}: HTTP {Status} {Body}", loadId, (int)response.StatusCode, text);
                }
                catch (Exception ex)
                {
                    // The dataloader records its own failures; this only fires if the event never got a reply.
                    // FailAsync only touches a run still in progress, so a load that did finish keeps its result.
                    _logger.LogError(ex, "Could not reach the local dataloader at {Url} for load {LoadId}", _invokeUrl, loadId);
                    await _runs.FailAsync(loadId, $"The local dataloader did not answer: {ex.Message}", _clock.GetUtcNow().UtcDateTime);
                }
                finally
                {
                    _oneAtATime.Release();
                }
            });
            _logger.LogInformation("Sent load {LoadId} for {Agency} to the local dataloader at {Url}", loadId, agency, _invokeUrl);
        }
    }
}
