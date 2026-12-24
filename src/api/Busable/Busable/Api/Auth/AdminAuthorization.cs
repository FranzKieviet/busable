using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Busable.Api.Auth
{
    /// <summary>
    /// Authorization for the admin endpoints. Every admin endpoint uses the one AdminOnly policy:
    /// a signed-in user with the admin role.
    /// </summary>
    /// <remarks>
    /// There is no sign-in yet, so in the deployed app no request can satisfy the policy: the only authentication
    /// scheme is <see cref="NoSignInHandler"/>, which never signs anyone in, and every admin request gets 401.
    /// Adding OAuth means replacing that scheme with a real one (e.g. AddJwtBearer) that puts the admin role on
    /// admins' tokens; the policy and the endpoints stay as they are.
    ///
    /// For local testing, a Development build outside Lambda instead signs every request in as a fake admin
    /// (<see cref="DevelopmentAdminHandler"/>). See <see cref="IsLocalDevelopment"/> for why the deployed app can't.
    /// </remarks>
    public static class AdminAuthorization
    {
        public const string Policy = "AdminOnly";
        public const string AdminRole = "admin";

        /// <summary>
        /// True only for a Development environment that is not running on Lambda. Terraform deploys the API with
        /// ASPNETCORE_ENVIRONMENT=Production, and Lambda always sets AWS_LAMBDA_FUNCTION_NAME, so even if the
        /// environment were changed to Development on the deployed function, the fake admin stays off.
        /// </summary>
        public static bool IsLocalDevelopment(IHostEnvironment environment) =>
            environment.IsDevelopment() && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("AWS_LAMBDA_FUNCTION_NAME"));

        public static IServiceCollection AddAdminAuthorization(this IServiceCollection services, IHostEnvironment environment)
        {
            if (IsLocalDevelopment(environment))
            {
                services.AddAuthentication(DevelopmentAdminHandler.SchemeName)
                    .AddScheme<AuthenticationSchemeOptions, DevelopmentAdminHandler>(DevelopmentAdminHandler.SchemeName, null);
            }
            else
            {
                services.AddAuthentication(NoSignInHandler.SchemeName)
                    .AddScheme<AuthenticationSchemeOptions, NoSignInHandler>(NoSignInHandler.SchemeName, null);
            }

            services.AddAuthorization(options =>
            {
                options.AddPolicy(Policy, policy => policy.RequireAuthenticatedUser().RequireRole(AdminRole));
            });
            return services;
        }
    }

    /// <summary>
    /// Stands in for OAuth until it is configured: never signs anyone in, so AdminOnly endpoints always return 401.
    /// </summary>
    public sealed class NoSignInHandler : AuthenticationHandler<AuthenticationSchemeOptions>
    {
        public const string SchemeName = "NoSignIn";

        public NoSignInHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
            : base(options, logger, encoder)
        {
        }

        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());
    }

    /// <summary>
    /// Local Development only (see <see cref="AdminAuthorization.IsLocalDevelopment"/>): signs every request in as an admin.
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
                new Claim(ClaimTypes.Role, AdminAuthorization.AdminRole),
            }, SchemeName);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
        }
    }
}
