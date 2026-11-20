using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Julekalender.Functions.Security;

public sealed class AdminAuth
{
    public const string AdminRole = "Calendar.Admin";
    private readonly IConfiguration _config;
    private readonly bool _mockMode;
    private TokenValidationParameters? _parameters;
    private ConfigurationManager<OpenIdConnectConfiguration>? _oidc;

    public AdminAuth(IConfiguration config, bool mockMode)
    {
        _config = config;
        _mockMode = mockMode;
    }

    public async Task<(bool Ok, string Actor, string? Error)> ValidateAsync(HttpRequest request)
    {
        var configuredPin = _config["Entra:AdminPin"] ?? _config["AdminPin"] ?? "007";
        var pinOk = request.Headers.TryGetValue("X-Admin-Pin", out var pinHeader)
                    && string.Equals(pinHeader.ToString(), configuredPin, StringComparison.Ordinal);

        // PIN/mock admin is allowed whenever explicitly enabled — useful for Dataverse smoke
        // before Entra SPA auth is wired. Disable Entra:AllowMockAdmin in real production.
        if (string.Equals(_config["Entra:AllowMockAdmin"], "true", StringComparison.OrdinalIgnoreCase))
        {
            var mockHeader = request.Headers.TryGetValue("X-Mock-Admin", out var mock) && mock == "true";
            if (mockHeader || pinOk)
            {
                if (!pinOk)
                {
                    return (false, "", "Ugyldig eller manglende admin-PIN");
                }

                return (true, mockHeader ? "mock-admin" : "pin-admin", null);
            }
        }

        if (!request.Headers.TryGetValue("Authorization", out var auth) || !auth.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return (false, "", "Missing bearer token");
        }

        var token = auth.ToString()["Bearer ".Length..].Trim();
        var tenantId = _config["Entra:TenantId"];
        var audience = _config["Entra:Audience"] ?? _config["Entra:ClientId"];
        if (string.IsNullOrWhiteSpace(tenantId) || string.IsNullOrWhiteSpace(audience))
        {
            return (false, "", "Entra is not configured");
        }

        try
        {
            var parameters = await GetValidationParametersAsync(tenantId, audience);
            var handler = new JwtSecurityTokenHandler();
            var principal = handler.ValidateToken(token, parameters, out _);
            if (!HasAdminRole(principal))
            {
                return (false, "", "Missing Calendar.Admin role");
            }

            var actor = principal.FindFirstValue("preferred_username")
                        ?? principal.FindFirstValue(ClaimTypes.Name)
                        ?? principal.FindFirstValue("oid")
                        ?? "admin";
            return (true, actor, null);
        }
        catch (Exception ex)
        {
            return (false, "", ex.Message);
        }
    }

    private static bool HasAdminRole(ClaimsPrincipal principal)
    {
        var roles = principal.FindAll(ClaimTypes.Role)
            .Concat(principal.FindAll("roles"))
            .Select(c => c.Value);
        return roles.Any(r => string.Equals(r, AdminRole, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<TokenValidationParameters> GetValidationParametersAsync(string tenantId, string audience)
    {
        if (_parameters != null)
        {
            return _parameters;
        }

        var metadataAddress = $"https://login.microsoftonline.com/{tenantId}/v2.0/.well-known/openid-configuration";
        _oidc ??= new ConfigurationManager<OpenIdConnectConfiguration>(
            metadataAddress,
            new OpenIdConnectConfigurationRetriever());

        var oidc = await _oidc.GetConfigurationAsync();
        _parameters = new TokenValidationParameters
        {
            ValidAudience = audience,
            ValidIssuers =
            [
                $"https://login.microsoftonline.com/{tenantId}/v2.0",
                $"https://sts.windows.net/{tenantId}/"
            ],
            IssuerSigningKeys = oidc.SigningKeys,
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true
        };
        return _parameters;
    }
}
