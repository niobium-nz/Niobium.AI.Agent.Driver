using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Niobium.AI.Agent.Driver.Contracts;
using Niobium.AI.Agent.Driver.Core;
using Niobium.AI.Agent.Driver.Core.Entities;

namespace Niobium.AI.Agent.Driver.Server.Security;

/// <summary>Bounds a TEST registry window and records only which approved caller matched.</summary>
public sealed class TestRegistryCallerVerification(IConfiguration configuration, TimeProvider clock,
    ILogger<TestRegistryCallerVerification> logger)
{
    private readonly IConfigurationSection settings = configuration.GetSection(nameof(TestRegistryCallerVerification));
    private readonly DateTimeOffset latestExpiry = clock.GetUtcNow().AddMinutes(15);

    public void RequireListingOnly(string? toolName)
    {
        if (settings.Exists() && (toolName != "list_agents" || !TryGetWindow(out _)))
        {
            throw new GatewayException(GatewayError.GatewayDisabled);
        }
    }

    public void RecordSuccessfulListing(CallerContext caller)
    {
        if (!TryGetWindow(out Guid runId)) { return; }

        string label = caller.PrincipalKey == settings["PrimaryPrincipal"] ? "A"
            : caller.PrincipalKey == settings["SecondaryPrincipal"] ? "B" : "unmatched";
        logger.LogInformation("TEST registry caller verified {RunId} {CallerLabel}", runId.ToString("N"), label);
    }

    private bool TryGetWindow(out Guid runId)
    {
        DateTimeOffset now = clock.GetUtcNow();
        string? primary = settings["PrimaryPrincipal"];
        string? secondary = settings["SecondaryPrincipal"];
        return Guid.TryParseExact(settings["RunId"], "N", out runId) && runId != Guid.Empty
            && configuration["WEBSITE_SITE_NAME"] == "niobiumagents-func-test"
            && configuration["WEBSITE_RESOURCE_GROUP"] == "rg-niobium-agents-test"
            && DateTimeOffset.TryParseExact(settings["ExpiresUtc"], "yyyy-MM-dd'T'HH:mm:ss'Z'",
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out DateTimeOffset expires)
            && expires > now && expires <= latestExpiry
            && AgentJob.IsPrincipal(primary) && AgentJob.IsPrincipal(secondary) && primary != secondary;
    }
}
