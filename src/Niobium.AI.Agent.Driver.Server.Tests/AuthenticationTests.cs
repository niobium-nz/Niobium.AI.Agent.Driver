using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.Azure.Functions.Worker.Extensions.Mcp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Niobium.AI.Agent.Driver.Contracts;
using Niobium.AI.Agent.Driver.Core;
using Niobium.AI.Agent.Driver.Server.Security;
using Niobium.AI.Agent.Driver.Server.Tools;

namespace Niobium.AI.Agent.Driver.Server.Tests;

[TestClass]
public sealed class AuthenticationTests
{
    private const string Tenant = "11111111-1111-1111-1111-111111111111";
    private const string Client = "22222222-2222-2222-2222-222222222222";
    private const string Subject = "33333333-3333-3333-3333-333333333333";
    private static GatewayAuthenticationOptions Settings() => new()
    { TenantId = Tenant, Audience = "api://gateway-test", AllowedClientIds = [Client] };

    [TestMethod]
    public async Task ValidSignatureAudienceScopeAndTenantProduceAnOpaquePrincipal()
    {
        using RSA rsa = RSA.Create(2048);
        RsaSecurityKey key = new(rsa) { KeyId = "test-key" };
        GatewayAuthenticationOptions settings = Settings();
        McpCallerContextAdapter adapter = Adapter(settings, key);
        CallerContext caller = await adapter.GetAsync(Context(Token(settings, key)), default);
        Assert.AreEqual("test-workspace", caller.WorkspaceKey);
        Assert.IsTrue(caller.HasDispatchScope);
        Assert.MatchesRegex("^[A-Za-z0-9_-]{43}$", caller.PrincipalKey);
        Assert.AreEqual(caller, await adapter.GetAsync(Context(Token(settings, key)), default));
        CallerContext other = await adapter.GetAsync(Context(Token(settings, key, subject: "44444444-4444-4444-4444-444444444444")), default);
        Assert.AreNotEqual(caller.PrincipalKey, other.PrincipalKey);
    }

    [TestMethod]
    public async Task SpoofedPlatformHeadersMissingBearerAndWrongTransportAreRejected()
    {
        using RSA rsa = RSA.Create(2048);
        RsaSecurityKey key = new(rsa) { KeyId = "test-key" };
        McpCallerContextAdapter adapter = Adapter(Settings(), key);
        ToolInvocationContext[] contexts =
        [
            new() { Name = "dispatch_agent" },
            new() { Name = "dispatch_agent", Transport = new HttpTransport("http-streamable")
                { Headers = new() { ["X-MS-CLIENT-PRINCIPAL"] = "forged", ["X-MS-CLIENT-PRINCIPAL-ID"] = Subject } } },
            new() { Name = "dispatch_agent", Transport = new HttpTransport("http-sse")
                { Headers = new() { ["Authorization"] = "Bearer " + Token(Settings(), key) } } },
            Context(""), Context("bad token"), Context(new string('x', 16385)), Context("not-a-jwt")
        ];
        foreach (ToolInvocationContext context in contexts)
        {
            GatewayException error = await Assert.ThrowsExactlyAsync<GatewayException>(() => adapter.GetAsync(context, default));
            Assert.AreEqual(GatewayError.Unauthenticated, error.Code);
        }
    }

    [TestMethod]
    [DataRow("audience")] [DataRow("audience-slash")] [DataRow("issuer")] [DataRow("expiry")] [DataRow("signature")]
    public async Task TokenValidationRejectsUntrustedTokens(string mutation)
    {
        using RSA rsa = RSA.Create(2048);
        using RSA other = RSA.Create(2048);
        RsaSecurityKey key = new(rsa) { KeyId = "test-key" };
        RsaSecurityKey otherKey = new(other) { KeyId = "test-key" };
        GatewayAuthenticationOptions settings = Settings();
        string? audience = mutation switch
        {
            "audience" => "wrong-audience",
            "audience-slash" => settings.Audience + "/",
            _ => null
        };
        string token = Token(settings, mutation == "signature" ? otherKey : key,
            audience: audience,
            issuer: mutation == "issuer" ? "https://untrusted.invalid" : null,
            expired: mutation == "expiry");
        GatewayException error = await Assert.ThrowsExactlyAsync<GatewayException>(() => Adapter(settings, key).GetAsync(Context(token), default));
        Assert.AreEqual(GatewayError.Unauthenticated, error.Code);
    }

    [TestMethod]
    [DataRow("tenant")] [DataRow("scope")] [DataRow("client")] [DataRow("subject")] [DataRow("app-only")]
    public async Task SignedButUnauthorizedClaimsAreDenied(string mutation)
    {
        using RSA rsa = RSA.Create(2048);
        RsaSecurityKey key = new(rsa) { KeyId = "test-key" };
        GatewayAuthenticationOptions settings = Settings();
        string token = Token(settings, key, tenant: mutation == "tenant" ? Guid.Empty.ToString("D") : null,
            scope: mutation == "scope" ? "Unrelated.Scope" : null,
            client: mutation == "client" ? Guid.Empty.ToString("D") : null,
            subject: mutation == "subject" ? "not-an-object-id" : null,
            appOnly: mutation == "app-only");
        GatewayException error = await Assert.ThrowsExactlyAsync<GatewayException>(() => Adapter(settings, key).GetAsync(Context(token), default));
        Assert.AreEqual(GatewayError.Forbidden, error.Code);
    }

    [TestMethod]
    public async Task DisabledInvalidConfigAndMetadataFailureNeverAuthenticate()
    {
        using RSA rsa = RSA.Create(2048);
        RsaSecurityKey key = new(rsa) { KeyId = "test-key" };
        GatewayAuthenticationOptions settings = Settings();
        ToolInvocationContext context = Context(Token(settings, key));
        GatewayFixture fixture = new();
        fixture.Options.Enabled = false;
        Discovery discovery = new(key);
        McpCallerContextAdapter adapter = new(Options.Create(settings), Options.Create(fixture.Options), discovery);
        Assert.AreEqual(GatewayError.GatewayDisabled, (await Assert.ThrowsExactlyAsync<GatewayException>(() => adapter.GetAsync(context, default))).Code);
        fixture.Options.Enabled = true;
        settings.AllowedClientIds = [];
        Assert.AreEqual(GatewayError.ConfigurationUnavailable, (await Assert.ThrowsExactlyAsync<GatewayException>(() => adapter.GetAsync(context, default))).Code);
        settings.AllowedClientIds = [Client];
        discovery.Failure = new IOException("private discovery detail");
        Assert.AreEqual(GatewayError.ConfigurationUnavailable, (await Assert.ThrowsExactlyAsync<GatewayException>(() => adapter.GetAsync(context, default))).Code);
        discovery.Failure = new OperationCanceledException();
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => adapter.GetAsync(context, default));
        discovery.Failure = null;
        discovery.Metadata.SigningKeys.Clear();
        await Assert.ThrowsExactlyAsync<GatewayException>(() => adapter.GetAsync(context, default));
        Assert.IsTrue(discovery.Refreshed);
    }

    [TestMethod]
    public void AuthenticationConfigurationIsNarrow()
    {
        GatewayAuthenticationOptions settings = Settings();
        Assert.IsTrue(settings.IsValid());
        Assert.AreEqual("https://login.microsoftonline.com/" + Tenant + "/v2.0", settings.Issuer);
        settings.TenantId = "common"; Assert.IsFalse(settings.IsValid()); settings.TenantId = Tenant;
        settings.Audience = " "; Assert.IsFalse(settings.IsValid()); settings.Audience = "api://test";
        settings.RequiredScope = "two scopes"; Assert.IsFalse(settings.IsValid()); settings.RequiredScope = "one";
        settings.AllowedClientIds = ["not-a-client"]; Assert.IsFalse(settings.IsValid());
    }

    [TestMethod]
    public async Task TestRegistryWindowRecordsLabelsOnlyAfterSignedListings()
    {
        const string secondarySubject = "44444444-4444-4444-4444-444444444444";
        using RSA rsa = RSA.Create(2048);
        RsaSecurityKey key = new(rsa) { KeyId = "test-key" };
        GatewayAuthenticationOptions settings = Settings();
        GatewayFixture fixture = new();
        fixture.Options.Enabled = false;
        RegistryClock clock = new();
        RegistryLogger logger = new();
        Dictionary<string, string?> fields = RegistryWindow();
        fields["TestRegistryCallerVerification:PrimaryPrincipal"] =
            StableIdentity.Derive("niobium-principal-v1", settings.Issuer, Tenant, "oid:" + Subject, Client);
        fields["TestRegistryCallerVerification:SecondaryPrincipal"] =
            StableIdentity.Derive("niobium-principal-v1", settings.Issuer, Tenant, "oid:" + secondarySubject, Client);
        IConfigurationRoot configuration = new ConfigurationBuilder().AddInMemoryCollection(fields).Build();
        TestRegistryCallerVerification verification = new(configuration, clock, logger);
        McpCallerContextAdapter adapter = new(Options.Create(settings), Options.Create(fixture.Options), new Discovery(key), verification);
        GatewayTools tools = new(adapter, fixture.ListFlow(), fixture.DispatchFlow(), Options.Create(fixture.Options), verification);
        string primaryBearer = Token(settings, key);

        var dispatch = await tools.DispatchAsync(Context(primaryBearer), default);
        Assert.AreEqual("gateway_disabled", dispatch.StructuredContent!["error_code"]!.GetValue<string>());
        var appOnly = await tools.ListAsync(Context(Token(settings, key, appOnly: true), "list_agents"), default);
        Assert.AreEqual("forbidden", appOnly.StructuredContent!["error_code"]!.GetValue<string>());
        Assert.AreEqual(0, logger.Messages.Count);
        foreach (string subject in new[] { Subject, secondarySubject })
        {
            var listing = await tools.ListAsync(Context(Token(settings, key, subject: subject), "list_agents"), default);
            Assert.IsFalse(listing.IsError == true);
            Assert.AreEqual(0, listing.StructuredContent!["agents"]!.AsArray().Count);
        }
        int grantQueries = fixture.Grants.Enumerations;
        string unapprovedBearer = Token(settings, key, subject: "55555555-5555-5555-5555-555555555555");
        var unapproved = await tools.ListAsync(Context(unapprovedBearer, "list_agents"), default);
        Assert.IsTrue(unapproved.IsError == true);
        Assert.AreEqual("forbidden", unapproved.StructuredContent!["error_code"]!.GetValue<string>());
        Assert.AreEqual(grantQueries, fixture.Grants.Enumerations);

        CallerContext primary = await adapter.GetAsync(Context(primaryBearer, "list_agents"), default);
        Guid runId = verification.AuthorizeListing(primary);
        configuration["TestRegistryCallerVerification:RunId"] = "22222222222222222222222222222222";
        GatewayException superseded = Assert.ThrowsExactly<GatewayException>(() =>
            verification.RecordSuccessfulListing(primary, runId));
        Assert.AreEqual(GatewayError.GatewayDisabled, superseded.Code);
        configuration["TestRegistryCallerVerification:RunId"] = runId.ToString("N");

        clock.Now = clock.Now.AddMinutes(6);
        var expired = await tools.ListAsync(Context(primaryBearer, "list_agents"), default);
        Assert.AreEqual("gateway_disabled", expired.StructuredContent!["error_code"]!.GetValue<string>());
        GatewayException expiredReceipt = Assert.ThrowsExactly<GatewayException>(() =>
            verification.RecordSuccessfulListing(primary, runId));
        Assert.AreEqual(GatewayError.GatewayDisabled, expiredReceipt.Code);
        fixture.Options.Enabled = true;
        var conflicting = await tools.DispatchAsync(Context(primaryBearer), default);
        Assert.AreEqual("gateway_disabled", conflicting.StructuredContent!["error_code"]!.GetValue<string>());
        CollectionAssert.AreEqual(new[]
        {
            "TEST registry caller verified 11111111111111111111111111111111 A",
            "TEST registry caller verified 11111111111111111111111111111111 B"
        }, logger.Messages);
        Assert.AreEqual(0, fixture.Provider.Calls.Count);
    }

    [TestMethod]
    [DataRow("WEBSITE_SITE_NAME", "niobiumagents-func-prod")]
    [DataRow("WEBSITE_RESOURCE_GROUP", "rg-niobium-agents-prod")]
    [DataRow("TestRegistryCallerVerification:RunId", "")]
    [DataRow("TestRegistryCallerVerification:OpensUtc", "2030-01-01T00:01:00Z")]
    [DataRow("TestRegistryCallerVerification:ExpiresUtc", "2030-01-01T00:16:00Z")]
    [DataRow("TestRegistryCallerVerification:PrimaryPrincipal", "invalid")]
    public void InvalidOrOutOfScopeRegistryWindowDeniesTools(string field, string value)
    {
        Dictionary<string, string?> fields = RegistryWindow();
        fields[field] = value;
        TestRegistryCallerVerification verification = new(new ConfigurationBuilder().AddInMemoryCollection(fields).Build(),
            new RegistryClock(), new RegistryLogger());
        Assert.IsTrue(verification.IsConfigured);
        Assert.IsFalse(verification.AllowsListing("list_agents"));
    }

    [TestMethod]
    public async Task TestRegistryWindowRequiresAnEmptyCallerPartition()
    {
        GatewayFixture fixture = new();
        await fixture.SeedAsync();
        fixture.Options.Enabled = false;
        var list = fixture.ListFlow();
        GatewayException error = await Assert.ThrowsExactlyAsync<GatewayException>(() =>
            list.VerifyEmptyRegistryAsync(fixture.Caller, default));
        Assert.AreEqual(GatewayError.ConfigurationUnavailable, error.Code);
        Assert.AreEqual(0, fixture.Registrations.Reads);
        Assert.AreEqual(0, fixture.Provider.Calls.Count);
    }

    private static Dictionary<string, string?> RegistryWindow() => new()
    {
        ["WEBSITE_SITE_NAME"] = "niobiumagents-func-test",
        ["WEBSITE_RESOURCE_GROUP"] = "rg-niobium-agents-test",
        ["TestRegistryCallerVerification:RunId"] = "11111111111111111111111111111111",
        ["TestRegistryCallerVerification:OpensUtc"] = "2030-01-01T00:00:00Z",
        ["TestRegistryCallerVerification:ExpiresUtc"] = "2030-01-01T00:05:00Z",
        ["TestRegistryCallerVerification:PrimaryPrincipal"] = StableIdentity.Derive("primary"),
        ["TestRegistryCallerVerification:SecondaryPrincipal"] = StableIdentity.Derive("secondary")
    };

    private sealed class RegistryClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class RegistryLogger : ILogger<TestRegistryCallerVerification>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }

    private static McpCallerContextAdapter Adapter(GatewayAuthenticationOptions settings, SecurityKey key) =>
        new(Options.Create(settings), Options.Create(new GatewayFixture().Options), new Discovery(key));
    private static ToolInvocationContext Context(string token, string name = "dispatch_agent") => new()
    {
        Name = name, Transport = new HttpTransport("http-streamable")
        { Headers = new(StringComparer.OrdinalIgnoreCase) { ["authorization"] = "Bearer " + token } }
    };
    private static string Token(GatewayAuthenticationOptions settings, SecurityKey key, string? audience = null,
        string? issuer = null, bool expired = false, string? tenant = null, string? scope = null,
        string? client = null, string? subject = null, bool appOnly = false)
    {
        Claim permission = appOnly ? new("roles", "Gateway.Health.Read") : new("scp", scope ?? "AgentGateway.Dispatch");
        SecurityTokenDescriptor descriptor = new()
        {
            Issuer = issuer ?? settings.Issuer, Audience = audience ?? settings.Audience,
            NotBefore = DateTime.UtcNow.AddHours(-1), Expires = DateTime.UtcNow.AddMinutes(expired ? -2 : 10),
            SigningCredentials = new(key, SecurityAlgorithms.RsaSha256),
            Subject = new ClaimsIdentity([
                new Claim("tid", tenant ?? Tenant), new Claim("oid", subject ?? Subject),
                new Claim("azp", client ?? Client), permission])
        };
        return new JwtSecurityTokenHandler().CreateEncodedJwt(descriptor);
    }
    private sealed class Discovery(SecurityKey key) : IConfigurationManager<OpenIdConnectConfiguration>
    {
        public OpenIdConnectConfiguration Metadata { get; } = Build(key);
        public Exception? Failure { get; set; }
        public bool Refreshed { get; private set; }
        public Task<OpenIdConnectConfiguration> GetConfigurationAsync(CancellationToken cancellationToken)
        {
            if (Failure is not null) { throw Failure; }
            return Task.FromResult(Metadata);
        }
        public void RequestRefresh() => Refreshed = true;
        private static OpenIdConnectConfiguration Build(SecurityKey key)
        {
            OpenIdConnectConfiguration configuration = new();
            configuration.SigningKeys.Add(key);
            return configuration;
        }
    }
}
