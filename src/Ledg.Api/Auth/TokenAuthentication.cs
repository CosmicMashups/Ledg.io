using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Ledg.Api.Auth;

/// <summary>
/// Validates access tokens from the configured issuer using its published public keys (asymmetric only:
/// no shared secret is ever given to this service).
/// </summary>
public static class TokenAuthentication
{
    public static void AddLedgTokens(this IServiceCollection services, IConfiguration config)
    {
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme).Configure(o =>
        {
            var issuer = config["LEDG_AUTH_ISSUER"];
            o.MapInboundClaims = false;   // keep "sub", "aal", "amr" as issued
            o.TokenValidationParameters = new TokenValidationParameters
            {
                ValidIssuer = issuer,
                ValidAudience = config["LEDG_AUTH_AUDIENCE"] ?? "authenticated",
                ValidAlgorithms = new[] { SecurityAlgorithms.EcdsaSha256, SecurityAlgorithms.RsaSha256 },
                ValidateIssuer = true, ValidateAudience = true, ValidateLifetime = true, ValidateIssuerSigningKey = true,
                RequireExpirationTime = true, ClockSkew = TimeSpan.FromSeconds(30)
            };
            if (string.IsNullOrWhiteSpace(issuer)) return;  // not configured: every token is rejected
            var keysUrl = config["LEDG_AUTH_JWKS_URL"] ?? issuer.TrimEnd('/') + "/.well-known/jwks.json";
            o.ConfigurationManager = new ConfigurationManager<OpenIdConnectConfiguration>(keysUrl, new KeySetRetriever(), new HttpDocumentRetriever());
        });
    }

    public sealed class KeySetRetriever : IConfigurationRetriever<OpenIdConnectConfiguration>
    {
        public async Task<OpenIdConnectConfiguration> GetConfigurationAsync(string address, IDocumentRetriever retriever, CancellationToken cancel)
        {
            var result = new OpenIdConnectConfiguration();
            foreach (var key in new JsonWebKeySet(await retriever.GetDocumentAsync(address, cancel)).GetSigningKeys())
                result.SigningKeys.Add(key);
            return result;
        }
    }
}
