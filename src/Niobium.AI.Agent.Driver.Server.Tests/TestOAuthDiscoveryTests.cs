using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Niobium.AI.Agent.Driver.Server.Security;

namespace Niobium.AI.Agent.Driver.Server.Tests;

[TestClass]
public sealed class TestOAuthDiscoveryTests
{
    private const string Tenant = "f1111111-1111-1111-1111-111111111111";
    private const string Audience = "a2222222-2222-2222-2222-222222222222";

    [TestMethod]
    public void PublishesVersionedEntraDiscoveryForTheCanonicalTestResource()
    {
        DefaultHttpContext context = new();
        context.Request.Host = new("other.example");
        GatewayAuthenticationOptions authentication = TestAuthentication();
        TestOAuthDiscovery discovery = new(new ConfigurationBuilder().AddInMemoryCollection(TestSettings()).Build(),
            Options.Create(authentication));

        OkObjectResult ok = Assert.IsInstanceOfType<OkObjectResult>(discovery.Run(context.Request));
        JsonElement metadata = JsonSerializer.SerializeToElement(ok.Value);
        Assert.AreEqual("https://niobiumagents-func-test.azurewebsites.net/runtime/webhooks/mcp",
            metadata.GetProperty("resource").GetString());
        CollectionAssert.AreEqual(new[] { $"https://login.microsoftonline.com/{Tenant}/oauth21/2026-08" },
            metadata.GetProperty("authorization_servers").EnumerateArray().Select(item => item.GetString()).ToArray());
        CollectionAssert.AreEqual(new[] { $"api://{Audience}/AgentGateway.Dispatch" },
            metadata.GetProperty("scopes_supported").EnumerateArray().Select(item => item.GetString()).ToArray());
        CollectionAssert.AreEqual(new[] { "header" },
            metadata.GetProperty("bearer_methods_supported").EnumerateArray().Select(item => item.GetString()).ToArray());
        Assert.AreEqual($"https://login.microsoftonline.com/{Tenant}/v2.0", authentication.Issuer);
    }

    [TestMethod]
    [DataRow("TestOAuthDiscovery:UseVersionedEntra", null)]
    [DataRow("AZURE_FUNCTIONS_ENVIRONMENT", "prod")]
    [DataRow("WEBSITE_SITE_NAME", "niobiumagents-func-prod")]
    [DataRow("WEBSITE_RESOURCE_GROUP", "rg-niobium-agents-prod")]
    [DataRow("WEBSITE_HOSTNAME", null)]
    [DataRow("WEBSITE_HOSTNAME", "niobiumagents-func-test-1234.westus2.azurewebsites.net")]
    [DataRow("WEBSITE_DEFAULT_HOSTNAME", "niobiumagents-func-test-1234.westus2.azurewebsites.net")]
    public void DiscoveryRequiresExplicitActivationOnTheTestSite(string setting, string? value)
    {
        Dictionary<string, string?> settings = TestSettings();
        settings[setting] = value;
        TestOAuthDiscovery discovery = new(new ConfigurationBuilder().AddInMemoryCollection(settings).Build(),
            Options.Create(TestAuthentication()));

        Assert.IsInstanceOfType<NotFoundResult>(discovery.Run(new DefaultHttpContext().Request));
    }

    [TestMethod]
    [DataRow("wrong-tenant", Audience, "AgentGateway.Dispatch")]
    [DataRow(Tenant, "api://wrong-audience", "AgentGateway.Dispatch")]
    [DataRow(Tenant, Audience, "different-scope")]
    public void DiscoveryRequiresValidEntraSettingsAndTheDispatchScope(string tenant, string audience, string scope)
    {
        GatewayAuthenticationOptions authentication = TestAuthentication();
        authentication.TenantId = tenant;
        authentication.Audience = audience;
        authentication.RequiredScope = scope;
        TestOAuthDiscovery discovery = new(new ConfigurationBuilder().AddInMemoryCollection(TestSettings()).Build(),
            Options.Create(authentication));

        Assert.IsInstanceOfType<NotFoundResult>(discovery.Run(new DefaultHttpContext().Request));
    }

    private static Dictionary<string, string?> TestSettings() => new()
    {
        ["TestOAuthDiscovery:UseVersionedEntra"] = "true",
        ["AZURE_FUNCTIONS_ENVIRONMENT"] = "test",
        ["WEBSITE_SITE_NAME"] = "niobiumagents-func-test",
        ["WEBSITE_RESOURCE_GROUP"] = "rg-niobium-agents-test",
        ["WEBSITE_HOSTNAME"] = "niobiumagents-func-test.azurewebsites.net"
    };

    private static GatewayAuthenticationOptions TestAuthentication() => new()
    {
        TenantId = Tenant.ToUpperInvariant(),
        Audience = Audience.ToUpperInvariant(),
        AllowedClientIds = ["33333333-3333-3333-3333-333333333333"]
    };
}
