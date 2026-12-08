using Busable.Data.Interfaces;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Busable.Data.Repositories
{
    public class SearchStatsRepository : ISearchStatsRepository
    {
        private readonly IMongoDatabase _database;
        private readonly string _searchStatsCollectionName;
        private readonly ILogger<SearchStatsRepository> _logger;

        // The whole count lives in one document so it can be bumped with a single atomic $inc
        private const string SearchCounterId = "searches";
        private const string CountField = "count";
        private const string UpdatedAtField = "updated_at";

        public SearchStatsRepository(IMongoDatabase database, string searchStatsCollectionName, ILogger<SearchStatsRepository> logger)
        {
            _database = database ?? throw new ArgumentNullException(nameof(database));
            _searchStatsCollectionName = searchStatsCollectionName ?? throw new ArgumentNullException(nameof(searchStatsCollectionName));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _logger.LogInformation("SearchStatsRepository initialized with database '{DatabaseName}' and collection: '{SearchStats}'", _database.DatabaseNamespace.DatabaseName, _searchStatsCollectionName);
        }

        private IMongoCollection<BsonDocument> GetSearchStatsCollection() => _database.GetCollection<BsonDocument>(_searchStatsCollectionName);

        private static readonly FilterDefinition<BsonDocument> SearchCounterFilter = Builders<BsonDocument>.Filter.Eq("_id", SearchCounterId);

        public async Task<long> IncrementSearchCountAsync()
        {
            // Upsert creates the collection and the counter document on the first search
            var update = Builders<BsonDocument>.Update
                .Inc(CountField, 1L)
                .CurrentDate(UpdatedAtField);
            var options = new FindOneAndUpdateOptions<BsonDocument>
            {
                IsUpsert = true,
                ReturnDocument = ReturnDocument.After
            };

            var doc = await GetSearchStatsCollection().FindOneAndUpdateAsync(SearchCounterFilter, update, options);
            var count = ReadCount(doc);
            _logger.LogInformation("IncrementSearchCountAsync: total searches is now {Count}", count);
            return count;
        }

        public async Task<long> GetSearchCountAsync()
        {
            var doc = await GetSearchStatsCollection().Find(SearchCounterFilter).FirstOrDefaultAsync();
            var count = ReadCount(doc);
            _logger.LogInformation("GetSearchCountAsync: total searches is {Count}", count);
            return count;
        }

        private static long ReadCount(BsonDocument? doc) =>
            doc != null && doc.TryGetValue(CountField, out var value) && value.IsNumeric ? value.ToInt64() : 0;
    }
}
