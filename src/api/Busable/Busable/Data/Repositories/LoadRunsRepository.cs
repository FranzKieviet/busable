using Busable.Business.Objects;
using Busable.Data.Interfaces;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Busable.Data.Repositories
{
    /// <summary>
    /// The load_runs collection, shared with the dataloader (dataloaders/lib/load_runs.py documents the fields).
    /// </summary>
    /// <remarks>
    /// A unique index on agency that only covers documents with in_progress = true allows one queued or running
    /// load per agency: a second insert for the same agency fails with a duplicate key error.
    /// </remarks>
    public class LoadRunsRepository : ILoadRunsRepository
    {
        public const string CollectionName = "load_runs";

        private readonly IMongoCollection<BsonDocument> _runs;
        private readonly ILogger<LoadRunsRepository> _logger;

        private const string LapsedError = "The load stopped reporting progress before it finished, so it most likely crashed or timed out. The live data was not changed.";

        public LoadRunsRepository(IMongoDatabase database, ILogger<LoadRunsRepository> logger)
        {
            ArgumentNullException.ThrowIfNull(database);
            _runs = database.GetCollection<BsonDocument>(CollectionName);
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        private Task EnsureIndexesAsync()
        {
            // Same definitions as the dataloader (lib/load_runs.py ensure_indexes); creating an existing index is a no-op
            var oneInProgress = new CreateIndexModel<BsonDocument>(
                Builders<BsonDocument>.IndexKeys.Ascending("agency"),
                new CreateIndexOptions<BsonDocument>
                {
                    Name = "one_in_progress_load_per_agency",
                    Unique = true,
                    PartialFilterExpression = Builders<BsonDocument>.Filter.Eq("in_progress", true),
                });
            var byAgency = new CreateIndexModel<BsonDocument>(
                Builders<BsonDocument>.IndexKeys.Ascending("agency").Descending("requested_at"),
                new CreateIndexOptions { Name = "agency_requested_at" });
            return _runs.Indexes.CreateManyAsync(new[] { oneInProgress, byAgency });
        }

        private static FilterDefinition<BsonDocument> InProgress(string agency) =>
            Builders<BsonDocument>.Filter.Eq("agency", agency) & Builders<BsonDocument>.Filter.Eq("in_progress", true);

        private static UpdateDefinition<BsonDocument> Failed(string error, DateTime now) =>
            Builders<BsonDocument>.Update
                .Set("status", LoadRunStatus.Failed)
                .Set("error", error)
                .Set("finished_at", now)
                .Unset("in_progress")
                .Unset("lease_expires_at");

        public async Task<bool> TryInsertQueuedAsync(string loadId, string agency, string requestedBy, DateTime now, DateTime leaseExpiresAt)
        {
            // Admin loads are rare, so make sure the indexes exist on each insert rather than caching a first attempt that may have failed
            await EnsureIndexesAsync();
            var doc = new BsonDocument
            {
                { "_id", loadId },
                { "agency", agency },
                { "status", LoadRunStatus.Queued },
                { "in_progress", true },
                { "requested_at", now },
                { "requested_by", requestedBy },
                { "lease_expires_at", leaseExpiresAt },
                { "started_at", BsonNull.Value },
                { "finished_at", BsonNull.Value },
                { "counts", new BsonDocument() },
                { "warnings", new BsonArray() },
                { "error", BsonNull.Value },
            };
            try
            {
                await _runs.InsertOneAsync(doc);
                return true;
            }
            catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
            {
                _logger.LogInformation("Load for {Agency} not queued: one is already in progress", agency);
                return false;
            }
        }

        public async Task<LoadRun?> GetAsync(string loadId)
        {
            var doc = await _runs.Find(Builders<BsonDocument>.Filter.Eq("_id", loadId)).FirstOrDefaultAsync();
            return doc is null ? null : Map(doc);
        }

        public async Task<LoadRun?> GetInProgressAsync(string agency)
        {
            var doc = await _runs.Find(InProgress(agency)).FirstOrDefaultAsync();
            return doc is null ? null : Map(doc);
        }

        public async Task<long> FailLapsedAsync(string agency, DateTime now)
        {
            var lapsed = InProgress(agency) & Builders<BsonDocument>.Filter.Lt("lease_expires_at", now);
            var result = await _runs.UpdateManyAsync(lapsed, Failed(LapsedError, now));
            if (result.ModifiedCount > 0)
            {
                _logger.LogWarning("Marked {Count} load(s) for {Agency} failed after their lease lapsed", result.ModifiedCount, agency);
            }
            return result.ModifiedCount;
        }

        public Task FailAsync(string loadId, string error, DateTime now) =>
            _runs.UpdateOneAsync(
                Builders<BsonDocument>.Filter.Eq("_id", loadId) & Builders<BsonDocument>.Filter.Eq("in_progress", true),
                Failed(error, now));

        private static DateTime? Date(BsonDocument doc, string field) =>
            doc.TryGetValue(field, out var value) && value.IsValidDateTime ? value.ToUniversalTime() : null;

        private static LoadRun Map(BsonDocument doc)
        {
            var counts = new Dictionary<string, long>();
            if (doc.TryGetValue("counts", out var countsValue) && countsValue.IsBsonDocument)
            {
                foreach (var element in countsValue.AsBsonDocument)
                {
                    if (element.Value.IsNumeric)
                    {
                        counts[element.Name] = element.Value.ToInt64();
                    }
                }
            }

            var warnings = doc.TryGetValue("warnings", out var warningsValue) && warningsValue.IsBsonArray
                ? warningsValue.AsBsonArray.Where(w => w.IsString).Select(w => w.AsString).ToList()
                : new List<string>();

            return new LoadRun
            {
                LoadId = doc["_id"].ToString()!,
                Agency = doc.GetValue("agency", "").AsString,
                Status = doc.GetValue("status", "").AsString,
                RequestedAt = Date(doc, "requested_at") ?? DateTime.MinValue,
                StartedAt = Date(doc, "started_at"),
                FinishedAt = Date(doc, "finished_at"),
                LeaseExpiresAt = Date(doc, "lease_expires_at"),
                Counts = counts,
                Warnings = warnings,
                Error = doc.TryGetValue("error", out var error) && error.IsString ? error.AsString : null,
            };
        }
    }
}
