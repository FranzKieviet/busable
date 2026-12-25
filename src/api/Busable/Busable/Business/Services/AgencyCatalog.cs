using System.Text.Json;
using System.Text.Json.Serialization;

namespace Busable.Business.Services
{
    /// <summary>
    /// An agency Busable can load, from agencies/agencies.json at the repo root.
    /// </summary>
    public sealed class Agency
    {
        [JsonPropertyName("id")]
        public string Id { get; init; } = string.Empty;

        [JsonPropertyName("display_name")]
        public string DisplayName { get; init; } = string.Empty;

        [JsonPropertyName("gtfs_url")]
        public string GtfsUrl { get; init; } = string.Empty;
    }

    /// <summary>
    /// The agencies that can be loaded. The same agencies.json is read by the dataloader, so the API
    /// only ever asks it to load an agency it knows; callers pick an id, never a URL.
    /// </summary>
    /// <remarks>
    /// The file lives outside this project's Docker build context, so the Dockerfile copies it in from a
    /// named build context and the csproj copies it to the output folder for local runs.
    /// </remarks>
    public sealed class AgencyCatalog
    {
        public const string FileName = "agencies.json";

        private readonly IReadOnlyDictionary<string, Agency> _byId;

        public AgencyCatalog(IEnumerable<Agency> agencies)
        {
            var byId = new Dictionary<string, Agency>(StringComparer.Ordinal);
            foreach (var agency in agencies)
            {
                if (string.IsNullOrWhiteSpace(agency.Id))
                {
                    throw new InvalidOperationException($"{FileName} has an agency without an id.");
                }
                if (!byId.TryAdd(agency.Id, agency))
                {
                    throw new InvalidOperationException($"Agency id '{agency.Id}' is listed twice in {FileName}.");
                }
            }
            if (byId.Count == 0)
            {
                throw new InvalidOperationException($"{FileName} lists no agencies.");
            }
            _byId = byId;
        }

        public IReadOnlyCollection<string> Ids => _byId.Keys.Order(StringComparer.Ordinal).ToList();

        public bool TryGet(string? id, out Agency agency)
        {
            agency = null!;
            return id is not null && _byId.TryGetValue(id, out agency!);
        }

        /// <summary>
        /// Reads agencies.json from AGENCIES_FILE if set, otherwise from next to the app. Throws if it is missing,
        /// so an image built without the list fails at startup rather than accepting no agencies.
        /// </summary>
        public static AgencyCatalog Load(string? path = null)
        {
            path ??= Environment.GetEnvironmentVariable("AGENCIES_FILE") ?? Path.Combine(AppContext.BaseDirectory, FileName);
            if (!File.Exists(path))
            {
                throw new FileNotFoundException($"Agency list not found at {path}.", path);
            }

            using var stream = File.OpenRead(path);
            var file = JsonSerializer.Deserialize<AgencyFile>(stream)
                ?? throw new InvalidOperationException($"{path} is empty.");
            return new AgencyCatalog(file.Agencies);
        }

        private sealed class AgencyFile
        {
            [JsonPropertyName("agencies")]
            public List<Agency> Agencies { get; init; } = new();
        }
    }
}
