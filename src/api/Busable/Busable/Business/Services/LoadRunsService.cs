using System.Security.Cryptography;
using Busable.Business.Interfaces;
using Busable.Business.Objects;
using Busable.Data.Interfaces;

namespace Busable.Business.Services
{
    public class LoadRunsService : ILoadRunsService
    {
        /// <summary>
        /// How long a run may sit queued before it is given up on. Lambda drops an async event it has not started
        /// within 10 minutes (maximum_event_age_in_seconds in terraform/lambda.tf), so a run still queued after this
        /// will never start. Once running, the dataloader keeps the lease renewed (dataloaders/lib/load_runs.py).
        /// </summary>
        public static readonly TimeSpan QueuedLease = TimeSpan.FromMinutes(15);

        private readonly ILoadRunsRepository _repository;
        private readonly AgencyCatalog _agencies;
        private readonly IDataloaderInvoker _invoker;
        private readonly TimeProvider _clock;
        private readonly ILogger<LoadRunsService> _logger;

        public LoadRunsService(ILoadRunsRepository repository, AgencyCatalog agencies, IDataloaderInvoker invoker, TimeProvider clock, ILogger<LoadRunsService> logger)
        {
            _repository = repository ?? throw new ArgumentNullException(nameof(repository));
            _agencies = agencies ?? throw new ArgumentNullException(nameof(agencies));
            _invoker = invoker ?? throw new ArgumentNullException(nameof(invoker));
            _clock = clock ?? throw new ArgumentNullException(nameof(clock));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        // Mongo keeps milliseconds; truncating keeps the times returned now equal to the ones read back later
        private DateTime Now()
        {
            var now = _clock.GetUtcNow().UtcDateTime;
            return now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMillisecond));
        }

        // Sorts by time, and is unique without coordination: 20261224_031500_9f2c1a7b
        private static string NewLoadId(DateTime now) => $"{now:yyyyMMdd_HHmmss}_{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4))}";

        public async Task<StartLoadResult> StartAsync(string? agency, string requestedBy, CancellationToken cancellationToken = default)
        {
            if (!_agencies.TryGet(agency, out var known))
            {
                return new StartLoadResult(StartLoadOutcome.UnknownAgency, null);
            }

            var now = Now();
            // A run that crashed never records a result; once its lease lapses it no longer blocks the agency
            await _repository.FailLapsedAsync(known.Id, now);

            var loadId = NewLoadId(now);
            if (!await _repository.TryInsertQueuedAsync(loadId, known.Id, requestedBy, now, now + QueuedLease))
            {
                return new StartLoadResult(StartLoadOutcome.AlreadyLoading, await _repository.GetInProgressAsync(known.Id));
            }

            try
            {
                await _invoker.StartAgencyLoadAsync(known.Id, loadId, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not start the dataloader for load {LoadId} ({Agency})", loadId, known.Id);
                var error = $"Could not start the dataloader: {ex.Message}";
                await _repository.FailAsync(loadId, error, Now());
                return new StartLoadResult(StartLoadOutcome.InvokeFailed, await _repository.GetAsync(loadId), error);
            }

            _logger.LogInformation("Load {LoadId} for {Agency} queued by {User}", loadId, known.Id, requestedBy);
            return new StartLoadResult(StartLoadOutcome.Started, await _repository.GetAsync(loadId));
        }

        public async Task<LoadRun?> GetAsync(string loadId)
        {
            var run = await _repository.GetAsync(loadId);
            if (run is { IsInProgress: true, LeaseExpiresAt: { } lease } && lease < Now())
            {
                await _repository.FailLapsedAsync(run.Agency, Now());
                run = await _repository.GetAsync(loadId);
            }
            return run;
        }
    }
}
