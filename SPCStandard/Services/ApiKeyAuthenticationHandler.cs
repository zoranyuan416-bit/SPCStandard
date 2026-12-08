using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace SPCStandard.Services;

public static class ApiKeyAuthentication
{
    public const string Scheme = "ApiKey";
    public const string HeaderName = "X-SPC-API-KEY";
    public const string IdentityApplicationScheme = "Identity.Application";
    public const string AllowedSchemes = IdentityApplicationScheme + "," + Scheme;
}

public sealed class ApiKeyAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IConfiguration configuration) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(ApiKeyAuthentication.HeaderName, out var values))
            return Task.FromResult(AuthenticateResult.NoResult());

        var configuredKey = configuration["Api:Key"];
        if (string.IsNullOrWhiteSpace(configuredKey))
            return Task.FromResult(AuthenticateResult.Fail("API key is not configured."));

        var providedKey = values.FirstOrDefault();
        if (!string.Equals(providedKey, configuredKey, StringComparison.Ordinal))
            return Task.FromResult(AuthenticateResult.Fail("Invalid API key."));

        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, "API_KEY"),
            new Claim(ClaimTypes.Name, "API Key Client")
        };
        var identity = new ClaimsIdentity(claims, ApiKeyAuthentication.Scheme);
        var principal = new ClaimsPrincipal(identity);
        var ticket = new AuthenticationTicket(principal, ApiKeyAuthentication.Scheme);
        return Task.FromResult(AuthenticateResult.Success(ticket));
    }
}
