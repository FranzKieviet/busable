using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Busable.Api.Auth
{
    /// <summary>
    /// Authentication and authorization for the whole API, using the shared Cognito user pool from franzkieviet-infra.
    /// </summary>
    /// <remarks>
    /// Callers get a 60 minute access token from the auth token endpoint and send it as "Authorization: Bearer ...".
    /// Every endpoint (the fallback policy) requires a valid access token from the shared app client whose
    /// cognito:groups claim contains <see cref="ApiGroup"/>. The admin/* endpoints (the AdminOnly policy) also
    /// require <see cref="AdminGroup"/>. Endpoints marked [AllowAnonymous], such as /health, need no token.
    ///
    /// For local testing, a Development build outside Lambda instead signs every request in as a fake user in both
    /// groups (<see cref="DevelopmentAdminHandler"/>). See <see cref="IsLocalDevelopment"/> for why the deployed app can't.
    /// </remarks>
    public static class AdminAuthorization
    {
        public const string Policy = "AdminOnly";

        /// <summary>Cognito group that may call the API at all. Must match terraform/groups.tf in franzkieviet-infra.</summary>
        public const string ApiGroup = "busable";

        /// <summary>Cognito group that may also call the admin/* endpoints.</summary>
        public const string AdminGroup = "busable-admin";

        public const string GroupsClaim = "cognito:groups";

        /// <summary>
        /// True only for a Development environment that is not running on Lambda. Terraform deploys the API with
        /// ASPNETCORE_ENVIRONMENT=Production, and Lambda always sets AWS_LAMBDA_FUNCTION_NAME, so even if the
        /// environment were changed to Development on the deployed function, the fake admin stays off.
        /// </summary>
        public static bool IsLocalDevelopment(IHostEnvironment environment) =>
            environment.IsDevelopment() && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("AWS_LAMBDA_FUNCTION_NAME"));

        public static IServiceCollection AddAdminAuthorization(this IServiceCollection services, IHostEnvironment environment, IConfiguration configuration)
        {
            if (IsLocalDevelopment(environment))
            {
                services.AddAuthentication(DevelopmentAdminHandler.SchemeName)
                    .AddScheme<AuthenticationSchemeOptions, DevelopmentAdminHandler>(DevelopmentAdminHandler.SchemeName, null);
            }
            else
            {
                // Terraform sets these from the /auth/* SSM parameters. Fail at startup rather than run unprotected.
                var issuer = configuration["Auth:Issuer"];
                var clientId = configuration["Auth:ClientId"];
                if (string.IsNullOrWhiteSpace(issuer) || string.IsNullOrWhiteSpace(clientId))
                {
                    throw new InvalidOperationException("Auth:Issuer and Auth:ClientId must be set.");
                }

                services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                    .AddJwtBearer(options =>
                    {
                        // Downloads the signing keys from <issuer>/.well-known/jwks.json and checks iss, exp and the signature
                        options.Authority = issuer;
                        // Keep claim names as Cognito writes them, e.g. "cognito:groups"
                        options.MapInboundClaims = false;
                        options.TokenValidationParameters = new TokenValidationParameters
                        {
                            ValidIssuer = issuer,
                            // Cognito access tokens have no "aud" claim; client_id is checked below instead
                            ValidateAudience = false,
                            ClockSkew = TimeSpan.FromMinutes(1),
                            // With MapInboundClaims off, User.Identity.Name would read a claim Cognito never sends;
                            // its access tokens carry the user name in "username" (recorded as requested_by on loads)
                            NameClaimType = "username",
                        };
                        options.Events = new JwtBearerEvents
                        {
                            OnTokenValidated = context =>
                            {
                                var principal = context.Principal;
                                // Reject ID tokens and tokens issued to any other app client in the pool
                                if (principal?.FindFirstValue("token_use") != "access")
                                {
                                    context.Fail("Not an access token.");
                                }
                                else if (principal.FindFirstValue("client_id") != clientId)
                                {
                                    context.Fail("Token was issued to a different client.");
                                }
                                return Task.CompletedTask;
                            },
                        };
                    });
            }

            services.AddAuthorization(options =>
            {
                // Applies to every endpoint without its own [Authorize] or [AllowAnonymous]
                options.FallbackPolicy = new AuthorizationPolicyBuilder()
                    .RequireAuthenticatedUser()
                    .RequireClaim(GroupsClaim, ApiGroup)
                    .Build();

                options.AddPolicy(Policy, policy => policy
                    .RequireAuthenticatedUser()
                    .RequireClaim(GroupsClaim, ApiGroup)
                    .RequireClaim(GroupsClaim, AdminGroup));
            });
            return services;
        }
    }

    /// <summary>
    /// Local Development only (see <see cref="AdminAuthorization.IsLocalDevelopment"/>): signs every request in as a
    /// user in both the API and admin groups, so no token is needed locally.
    /// </summary>
    public sealed class DevelopmentAdminHandler : AuthenticationHandler<AuthenticationSchemeOptions>
    {
        public const string SchemeName = "DevelopmentAdmin";
        public const string UserName = "local-dev-admin";

        public DevelopmentAdminHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
            : base(options, logger, encoder)
        {
        }

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var identity = new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.Name, UserName),
                new Claim(AdminAuthorization.GroupsClaim, AdminAuthorization.ApiGroup),
                new Claim(AdminAuthorization.GroupsClaim, AdminAuthorization.AdminGroup),
            }, SchemeName);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
        }
    }
}
