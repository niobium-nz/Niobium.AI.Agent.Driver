using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Niobium.AI.Agent.Driver.Server.Security;

namespace Niobium.AI.Agent.Driver.Server;

/// <summary>Publishes discovery for the versioned Entra OAuth profile on the approved TEST site.</summary>
public sealed class TestOAuthDiscovery(IConfiguration configuration, IOptions<GatewayAuthenticationOptions> authentication)
{
    private const string Site = "niobiumagents-func-test";
    private const string Host = Site + ".azurewebsites.net";
    private const string Resource = "https://" + Host + "/runtime/webhooks/mcp";

    [Function(nameof(TestOAuthDiscovery))]
    public IActionResult Run([HttpTrigger(AuthorizationLevel.Anonymous, "get",
        Route = ".well-known/oauth-protected-resource/runtime/webhooks/mcp")] HttpRequest request)
    {
        string? deployedHost = configuration["WEBSITE_DEFAULT_HOSTNAME"] ?? configuration["WEBSITE_HOSTNAME"];
        if (configuration["TestOAuthDiscovery:UseVersionedEntra"] != "true"
            || configuration["AZURE_FUNCTIONS_ENVIRONMENT"] != "test"
            || configuration["WEBSITE_SITE_NAME"] != Site
            || configuration["WEBSITE_RESOURCE_GROUP"] != "rg-niobium-agents-test"
            || !string.Equals(deployedHost, Host, StringComparison.OrdinalIgnoreCase))
        {
            return new NotFoundResult();
        }

        GatewayAuthenticationOptions options = authentication.Value;
        if (!options.IsValid() || !Guid.TryParseExact(options.Audience, "D", out Guid audience)
            || options.RequiredScope != "AgentGateway.Dispatch")
        {
            return new NotFoundResult();
        }

        // Microsoft publishes the OAuth metadata at this issuer and signs access tokens with the v2 issuer.
        return new OkObjectResult(new
        {
            resource = Resource,
            authorization_servers = new[] { $"https://login.microsoftonline.com/{options.CanonicalTenantId}/oauth21/2026-08" },
            scopes_supported = new[] { $"api://{audience:D}/{options.RequiredScope}" },
            bearer_methods_supported = new[] { "header" }
        });
    }
}
