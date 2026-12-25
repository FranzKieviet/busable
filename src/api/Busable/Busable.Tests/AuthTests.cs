using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;

namespace Busable.Tests
{
    public class AuthTests : IClassFixture<ApiFactory>
    {
        private static readonly string[] ApiOnly = { "busable" };
        private static readonly string[] Admin = { "busable", "busable-admin" };

        private readonly ApiFactory _factory;

        public AuthTests(ApiFactory factory) => _factory = factory;

        private HttpClient Client(string? token = null)
        {
            var client = _factory.CreateClient();
            if (token is not null)
            {
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }
            return client;
        }

        private static Task<HttpResponseMessage> StartLoad(HttpClient client) =>
            client.PostAsJsonAsync("/admin/loads", new { agency = "ac-transit" });

        [Fact]
        public async Task Health_needs_no_token()
        {
            var response = await Client().GetAsync("/health");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        [Fact]
        public async Task Every_endpoint_needs_a_token()
        {
            var client = Client();
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/stats/searches")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await StartLoad(client)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/admin/loads/x")).StatusCode);
        }

        [Fact]
        public async Task Api_group_can_call_public_endpoints_but_not_admin()
        {
            var client = Client(ApiFactory.Token(ApiOnly));
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/stats/searches")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await StartLoad(client)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/admin/loads/x")).StatusCode);
        }

        [Fact]
        public async Task Admin_group_alone_is_not_enough()
        {
            var client = Client(ApiFactory.Token(new[] { "busable-admin" }));
            Assert.Equal(HttpStatusCode.Forbidden, (await StartLoad(client)).StatusCode);
        }

        [Fact]
        public async Task No_groups_is_forbidden()
        {
            var client = Client(ApiFactory.Token(groups: null));
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/stats/searches")).StatusCode);
        }

        [Fact]
        public async Task Admin_can_start_and_read_loads_and_is_recorded_as_the_requester()
        {
            var client = Client(ApiFactory.Token(Admin, username: "admin@example.com"));
            Assert.Equal(HttpStatusCode.Accepted, (await StartLoad(client)).StatusCode);
            Assert.Equal("admin@example.com", _factory.LoadRuns.LastRequestedBy);
            // Authorized: the fake service has no such load
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/admin/loads/x")).StatusCode);
        }

        public static TheoryData<string, string> BadTokens() => new()
        {
            { "id token", ApiFactory.Token(Admin, tokenUse: "id") },
            { "other app client", ApiFactory.Token(Admin, clientId: "someone-elses-client") },
            { "other issuer", ApiFactory.Token(Admin, issuer: "https://cognito-idp.us-west-2.amazonaws.com/us-west-2_OTHER") },
            { "expired", ApiFactory.Token(Admin, expires: DateTime.UtcNow.AddMinutes(-5)) },
            { "signed with another key", ApiFactory.Token(Admin, key: new RsaSecurityKey(RSA.Create(2048)) { KeyId = "test-key" }) },
            { "not a token", "not-a-jwt" },
        };

        [Theory]
        [MemberData(nameof(BadTokens))]
        public async Task Bad_tokens_are_rejected(string why, string token)
        {
            var client = Client(token);
            Assert.True((await StartLoad(client)).StatusCode == HttpStatusCode.Unauthorized, why);
            Assert.True((await client.GetAsync("/stats/searches")).StatusCode == HttpStatusCode.Unauthorized, why);
        }
    }

    public class StartupTests
    {
        [Fact]
        public void Deployed_app_without_auth_settings_refuses_to_start()
        {
            using var factory = new ApiFactory { ConfigureAuth = false };
            var error = Assert.ThrowsAny<Exception>(() => factory.CreateClient());
            Assert.Contains("Auth:Issuer", error.ToString());
        }

        [Fact]
        public async Task Local_development_signs_every_request_in_as_an_admin()
        {
            using var factory = new ApiFactory { Environment = "Development", ConfigureAuth = false };
            var client = factory.CreateClient();
            Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsJsonAsync("/admin/loads", new { agency = "ac-transit" })).StatusCode);
        }

        [Fact]
        public async Task Development_on_lambda_still_requires_a_token()
        {
            System.Environment.SetEnvironmentVariable("AWS_LAMBDA_FUNCTION_NAME", "busable-api");
            try
            {
                using var factory = new ApiFactory { Environment = "Development" };
                var client = factory.CreateClient();
                Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/admin/loads", new { agency = "ac-transit" })).StatusCode);
            }
            finally
            {
                System.Environment.SetEnvironmentVariable("AWS_LAMBDA_FUNCTION_NAME", null);
            }
        }
    }
}
