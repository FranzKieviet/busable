using Amazon.Lambda;
using Microsoft.Extensions.Caching.Memory;
using Busable.Api.Auth;
using Busable.Business.Interfaces;
using Busable.Business.Objects;
using Busable.Business.Services;
using Microsoft.OpenApi;
using System.Text.Json.Nodes;
using Busable.Data.Interfaces;
using Busable.Data.Repositories;
using MongoDB.Driver;
using MongoDB.Bson;
using System.Text.RegularExpressions;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddControllers();

// Determine the MongoDB connection string. Priority:
// 1. Configuration (appsettings) Mongo:ConnectionString
// 2. MONGO_CONNECTION env var (full connection string)
// 3. MONGO_USER, MONGO_PASSWORD, MONGO_HOST env vars (built URI)
// 4. Fallback to localhost host without auth for local development
var mongoConnectionString = builder.Configuration.GetConnectionString("MongoDb")
    ?? builder.Configuration["Mongo:ConnectionString"]
    ?? Environment.GetEnvironmentVariable("MONGO_CONNECTION")
    ?? "mongodb://busable-local-mongo:27017";

mongoConnectionString = mongoConnectionString?.Trim() ?? throw new InvalidOperationException("Mongo connection string is null or empty.");

var mongoDatabaseName = builder.Configuration.GetValue<string>("Mongo:DatabaseName")
    ?? Environment.GetEnvironmentVariable("MONGO_DATABASE_NAME")
    ?? "busable_feat_routing";

builder.Services.AddSingleton<IMongoClient>(_ => new MongoClient(mongoConnectionString));
builder.Services.AddSingleton<IMongoDatabase>(sp => sp.GetRequiredService<IMongoClient>().GetDatabase(mongoDatabaseName));

// Every agency's stops and routes live in these two collections; the dataloader flags the live copy with is_active
var stopsCollectionName = Environment.GetEnvironmentVariable("MONGO__STOPS_COLLECTION_NAME") ?? "stops";
var routesCollectionName = Environment.GetEnvironmentVariable("MONGO__ROUTES_COLLECTION_NAME") ?? "routes";
// Every region's places live in this collection; the dataloader flags the live copy with is_active
var placesCollectionName = Environment.GetEnvironmentVariable("MONGO__PLACES_COLLECTION_NAME") ?? "places";
// Dev and prod keep separate search counts; Terraform sets the name per environment, local runs count as dev
var searchStatsCollectionName = Environment.GetEnvironmentVariable("MONGO__SEARCH_STATS_COLLECTION_NAME") ?? "search_stats_dev";

builder.Services.AddSingleton<IBusStopsRepository>(sp =>
    new BusStopRepository(
        sp.GetRequiredService<IMongoDatabase>(),
        stopsCollectionName,
        routesCollectionName,
        sp.GetRequiredService<ILogger<BusStopRepository>>()
    ));
builder.Services.AddSingleton<IPlacesRepository>(sp =>
    new PlacesRepository(
        sp.GetRequiredService<IMongoDatabase>(),
        placesCollectionName,
        sp.GetRequiredService<ILogger<PlacesRepository>>()
    ));
builder.Services.AddSingleton<ISearchStatsRepository>(sp =>
    new SearchStatsRepository(
        sp.GetRequiredService<IMongoDatabase>(),
        searchStatsCollectionName,
        sp.GetRequiredService<ILogger<SearchStatsRepository>>()
    ));
builder.Services.AddScoped<IBusStopsService, BusStopsService>();
builder.Services.AddScoped<IPlacesService, PlacesService>();
builder.Services.AddScoped<ISearchStatsService, SearchStatsService>();

// Walking routes come from Geoapify, with recent ones kept in memory. Without Geoapify:ApiKey only walking-route fails.
builder.Services.AddMemoryCache(options => options.SizeLimit = 5000);
builder.Services.AddHttpClient<GeoapifyWalkingRouteProvider>(client =>
{
    client.BaseAddress = new Uri("https://api.geoapify.com/");
    client.Timeout = TimeSpan.FromSeconds(5);
});
builder.Services.AddTransient<IWalkingRouteProvider>(sp => new CachedWalkingRouteProvider(
    sp.GetRequiredService<GeoapifyWalkingRouteProvider>(),
    sp.GetRequiredService<IMemoryCache>()));

// Agency loads (admin/loads). The agency list is read once at startup; a missing or invalid file stops the app.
var agencyCatalog = AgencyCatalog.Load();
builder.Services.AddSingleton(agencyCatalog);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ILoadRunsRepository>(sp =>
    new LoadRunsRepository(sp.GetRequiredService<IMongoDatabase>(), sp.GetRequiredService<ILogger<LoadRunsRepository>>()));
builder.Services.AddScoped<ILoadRunsService, LoadRunsService>();

// The deployed API invokes the dataloader Lambda asynchronously (Terraform sets DATALOADER_FUNCTION_NAME).
// Local Development can instead post the same event to a dataloader running on this machine (scripts/docker-compose.yml).
var dataloaderFunctionName = Environment.GetEnvironmentVariable("DATALOADER_FUNCTION_NAME");
var localDataloaderUrl = builder.Configuration["Dataloader:LocalInvokeUrl"];
if (AdminAuthorization.IsLocalDevelopment(builder.Environment) && !string.IsNullOrWhiteSpace(localDataloaderUrl))
{
    builder.Services.AddSingleton<IDataloaderInvoker>(sp => new LocalHttpDataloaderInvoker(
        // The local emulator answers only when the load is done, which can take many minutes
        new HttpClient { Timeout = Timeout.InfiniteTimeSpan },
        new Uri(localDataloaderUrl),
        sp.GetRequiredService<ILoadRunsRepository>(),
        sp.GetRequiredService<TimeProvider>(),
        sp.GetRequiredService<ILogger<LocalHttpDataloaderInvoker>>()));
}
else if (!string.IsNullOrWhiteSpace(dataloaderFunctionName))
{
    builder.Services.AddSingleton<IAmazonLambda>(_ => new AmazonLambdaClient());
    builder.Services.AddSingleton<IDataloaderInvoker>(sp => new LambdaDataloaderInvoker(
        sp.GetRequiredService<IAmazonLambda>(),
        dataloaderFunctionName,
        sp.GetRequiredService<ILogger<LambdaDataloaderInvoker>>()));
}
else
{
    builder.Services.AddSingleton<IDataloaderInvoker, UnconfiguredDataloaderInvoker>();
}

// Every endpoint needs a Cognito access token in the busable group; admin/* also needs busable-admin.
// See Api/Auth/AdminAuthorization.cs.
builder.Services.AddAdminAuthorization(builder.Environment, builder.Configuration);

// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi(options =>
{
    // Document the agency field of POST admin/loads as an enum of the ids in agencies.json
    options.AddSchemaTransformer((schema, context, _) =>
    {
        if (context.JsonTypeInfo.Type == typeof(StartLoadRequest)
            && schema.Properties is not null
            && schema.Properties.TryGetValue("agency", out var agencySchema)
            && agencySchema is OpenApiSchema agencyProperty)
        {
            agencyProperty.Enum = agencyCatalog.Ids.Select(id => (JsonNode)JsonValue.Create(id)!).ToList();
        }
        return Task.CompletedTask;
    });
});

builder.Services.AddHealthChecks();

var app = builder.Build();

app.MapHealthChecks("/health").AllowAnonymous();

static string? BuildMongoConnectionStringFromEnv()
{
    var envUser = Environment.GetEnvironmentVariable("MONGO_USER");
    var envPass = Environment.GetEnvironmentVariable("MONGO_PASSWORD");
    var envHost = Environment.GetEnvironmentVariable("MONGO_HOST");
    if (!string.IsNullOrWhiteSpace(envUser) && !string.IsNullOrWhiteSpace(envPass) && !string.IsNullOrWhiteSpace(envHost))
    {
        return $"mongodb://{Uri.EscapeDataString(envUser)}:{Uri.EscapeDataString(envPass)}@{envHost}/?authSource=admin";
    }

    //If you get a ping error run this command: docker network connect scripts_default Busable

    return null;
}

static string MaskConnectionString(string connectionString)
{
    if (string.IsNullOrEmpty(connectionString)) return connectionString;

    // Try to mask common credential patterns user:pass@host or mongodb://user:pass@...
    // This is a best-effort mask for logging only.
    try
    {
        // Replace password between ':' and '@' with '****'
        return Regex.Replace(connectionString, "(://[^:@/]+:)([^@/]+)(@)", m => $"{m.Groups[1].Value}****{m.Groups[3].Value}");
    }
    catch
    {
        return connectionString;
    }
}

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    // Swagger UI at /swagger, reading the document MapOpenApi serves
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/openapi/v1.json", "Busable API v1");
    });
}

app.UseHttpsRedirection();

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();

app.Run();

// Lets the API tests (Busable.Tests) start the app with WebApplicationFactory<Program>
public partial class Program { }
