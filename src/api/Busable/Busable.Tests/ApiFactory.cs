using System.Security.Cryptography;
using Busable.Business.Interfaces;
using Busable.Business.Objects;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

// Some tests set process environment variables, so tests run one at a time
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Busable.Tests
{
    /// <summary>
    /// Starts the API as deployed (Production, JWT auth) with a stand-in for Cognito: tokens are signed with a key
    /// made here, and the app gets that key directly instead of downloading Cognito's, so nothing calls AWS.
    /// The services behind the endpoints are fakes, so no MongoDB is needed.
    /// </summary>
    public sealed class ApiFactory : WebApplicationFactory<Program>
    {
        public const string Issuer = "https://cognito-idp.us-west-2.amazonaws.com/us-west-2_TEST";
        public const string ClientId = "test-client";

        public static readonly RsaSecurityKey SigningKey = new(RSA.Create(2048)) { KeyId = "test-key" };

        public string Environment { get; init; } = "Production";
        public bool ConfigureAuth { get; init; } = true;

        public FakeLoadRunsService LoadRuns { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(Environment);
            // UseSetting, not ConfigureAppConfiguration: Program.cs reads these while registering services
            builder.UseSetting("Mongo:ConnectionString", "mongodb://localhost:1");
            builder.UseSetting("Mongo:DatabaseName", "busable_tests");
            if (ConfigureAuth)
            {
                builder.UseSetting("Auth:Issuer", Issuer);
                builder.UseSetting("Auth:ClientId", ClientId);
            }

            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ILoadRunsService>();
                services.AddSingleton<ILoadRunsService>(LoadRuns);
                services.RemoveAll<ISearchStatsService>();
                services.AddSingleton<ISearchStatsService, FakeSearchStatsService>();

                // Serve the test key as the issuer's signing keys instead of fetching <issuer>/.well-known/jwks.json
                services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
                {
                    var configuration = new OpenIdConnectConfiguration { Issuer = Issuer };
                    configuration.SigningKeys.Add(SigningKey);
                    options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
                });
            });
        }

        /// <summary>A token shaped like a Cognito access token; each argument can be changed to make a bad one.</summary>
        public static string Token(
            string[]? groups = null,
            string tokenUse = "access",
            string clientId = ClientId,
            string issuer = Issuer,
            string username = "someone@example.com",
            DateTime? expires = null,
            SecurityKey? key = null)
        {
            var exp = expires ?? DateTime.UtcNow.AddMinutes(60);
            var claims = new Dictionary<string, object>
            {
                ["sub"] = "0000-test",
                ["token_use"] = tokenUse,
                ["client_id"] = clientId,
                ["username"] = username,
            };
            if (groups is not null)
            {
                claims["cognito:groups"] = groups;
            }

            return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = issuer,
                IssuedAt = exp.AddMinutes(-60),
                NotBefore = exp.AddMinutes(-60),
                Expires = exp,
                Claims = claims,
                SigningCredentials = new SigningCredentials(key ?? SigningKey, SecurityAlgorithms.RsaSha256),
            });
        }
    }

    public sealed class FakeLoadRunsService : ILoadRunsService
    {
        public string? LastRequestedBy { get; private set; }

        public Task<StartLoadResult> StartAsync(string? agency, string requestedBy, CancellationToken cancellationToken = default)
        {
            LastRequestedBy = requestedBy;
            var run = new LoadRun { LoadId = "test-load", Agency = agency ?? "", Status = LoadRunStatus.Queued, RequestedAt = DateTime.UtcNow };
            return Task.FromResult(new StartLoadResult(StartLoadOutcome.Started, run));
        }

        // No run exists: an authorized caller gets 404, an unauthorized one never gets this far
        public Task<LoadRun?> GetAsync(string loadId) => Task.FromResult<LoadRun?>(null);
    }

    public sealed class FakeSearchStatsService : ISearchStatsService
    {
        public Task RecordSearchAsync() => Task.CompletedTask;

        public Task<SearchStatsResponse> GetSearchStatsAsync() => Task.FromResult(new SearchStatsResponse { TotalSearches = 42 });
    }
}
