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
    public bool IsConfigured => settings.Exists();

    public bool AllowsListing(string? toolName) => toolName == "list_agents" && TryGetWindow(out _);

    public Guid AuthorizeListing(CallerContext caller)
    {
        _ = RequireApprovedLabel(caller, out Guid runId);
        return runId;
    }

    public void RecordSuccessfulListing(CallerContext caller, Guid authorizedRunId)
    {
        string label = RequireApprovedLabel(caller, out Guid runId);
        if (runId != authorizedRunId) { throw new GatewayException(GatewayError.GatewayDisabled); }
        logger.LogInformation("TEST registry caller verified {RunId} {CallerLabel}", runId.ToString("N"), label);
    }

    private string RequireApprovedLabel(CallerContext caller, out Guid runId)
    {
        if (!TryGetWindow(out runId)) { throw new GatewayException(GatewayError.GatewayDisabled); }
        if (caller.PrincipalKey == settings["PrimaryPrincipal"]) { return "A"; }
        if (caller.PrincipalKey == settings["SecondaryPrincipal"]) { return "B"; }
        throw new GatewayException(GatewayError.Forbidden);
    }

    private bool TryGetWindow(out Guid runId)
    {
        DateTimeOffset now = clock.GetUtcNow();
        string? primary = settings["PrimaryPrincipal"];
        string? secondary = settings["SecondaryPrincipal"];
        return Guid.TryParseExact(settings["RunId"], "N", out runId) && runId != Guid.Empty
            && configuration["WEBSITE_SITE_NAME"] == "niobiumagents-func-test"
            && configuration["WEBSITE_RESOURCE_GROUP"] == "rg-niobium-agents-test"
            && TryGetTime("OpensUtc", out DateTimeOffset opens) && TryGetTime("ExpiresUtc", out DateTimeOffset expires)
            && opens <= now && expires > now && expires - opens <= TimeSpan.FromMinutes(15)
            && AgentJob.IsPrincipal(primary) && AgentJob.IsPrincipal(secondary) && primary != secondary;
    }

    private bool TryGetTime(string key, out DateTimeOffset timestamp) =>
        DateTimeOffset.TryParseExact(settings[key], "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out timestamp);
}
