using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Context.Features;
using Microsoft.Azure.Functions.Worker.Extensions.Mcp;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Protocol;
using Niobium.AI.Agent.Driver.Contracts;
using Niobium.AI.Agent.Driver.Core;
using Niobium.AI.Agent.Driver.Core.Flows;
using Niobium.AI.Agent.Driver.Server.Integration;
using Niobium.AI.Agent.Driver.Server.Security;
using Niobium.AI.Agent.Driver.Server.Tools;

namespace Niobium.AI.Agent.Driver.Server.Tests;

public sealed partial class WorkspaceAgentClientTests
{
    private const string Credits = """{"error":{"code":"insufficient_workspace_credits","message":"private-test-message"}}""";
    private const string RequestId = "req_0123456789abcdef0123456789abcdef";

    [TestMethod]
    [DataRow("credits", "insufficient_workspace_credits")]
    [DataRow("other", "upstream_configuration")]
    [DataRow("empty", "upstream_configuration")]
    [DataRow("malformed", "upstream_configuration")]
    [DataRow("duplicate", "upstream_configuration")]
    [DataRow("oversized", "upstream_configuration")]
    [DataRow("chunked", "upstream_configuration")]
    [DataRow("timeout", "upstream_configuration")]
    [DataRow("cancelled", "upstream_configuration")]
    public async Task DispatchAgentClassifiesConflictWithoutAnotherPost(string fixture, string expected)
    {
        GatewayFixture f = new();
        await f.SeedAsync();
        using CancellationTokenSource caller = new();
        using RecordingHttpHandler handler = new((_, _) =>
        {
            HttpContent content = fixture switch
            {
                "credits" => new StringContent(Credits),
                "other" => new StringContent("""{"error":{"code":"private_code","message":"insufficient_workspace_credits"}}"""),
                "empty" => new StringContent(""),
                "malformed" => new StringContent("{"),
                "duplicate" => new StringContent("""{"error":{"code":"private_code","code":"insufficient_workspace_credits"}}"""),
                "oversized" => new StringContent(Credits + new string(' ', 4097)),
                "chunked" => new StreamContent(new Chunked(Encoding.UTF8.GetBytes(Credits + new string(' ', 4097)))),
                "timeout" => new StreamContent(new Slow(null)),
                _ => new StreamContent(new Slow(caller))
            };
            HttpResponseMessage response = new(HttpStatusCode.Conflict) { Content = content };
            response.Headers.Add("x-request-id", RequestId);
            return Task.FromResult(response);
        });
        using HttpClient http = new(handler);
        RecordingLogger logger = new();
        RecordingDelay delay = new();
        WorkspaceAgentClient client = new(http, Options.Create(f.Options), delay, TimeProvider.System, logger);
        DispatchAgentFlow flow = new(f.RegistrationDomains(), f.GrantDomains(), client, Options.Create(f.Options), TimeProvider.System);
        NativeGatewayFunctions entry = new(new(new ConflictCaller(f.Caller), f.ListFlow(), flow, Options.Create(f.Options)));
        CallToolResult result = await entry.DispatchAsync(new() { Name = "dispatch_agent" }, new FunctionBinding(f.Request), caller.Token);
        Assert.IsTrue(result.IsError == true);
        Assert.AreEqual("rejected", (string?)result.StructuredContent!["dispatch_state"]);
        Assert.AreEqual("operator_action_required", (string?)result.StructuredContent["retry_advice"]);
        Assert.AreEqual(expected, (string?)result.StructuredContent["error_code"]);
        Assert.AreEqual(1, handler.Bodies.Count);
        Assert.AreEqual(0, delay.Delays.Count);
        string text = ((TextContentBlock)result.Content.Single()).Text;
        Assert.IsTrue(JsonElement.DeepEquals(JsonSerializer.Deserialize<JsonElement>(text), JsonSerializer.SerializeToElement(result.StructuredContent)));
        string all = text + string.Join('\n', logger.Messages);
        foreach (string secret in new[] { RequestId, "private_code", "private-test-message", f.Registration.ApiChannelId, f.Request.Input.Task })
        { Assert.IsFalse(all.Contains(secret, StringComparison.Ordinal)); }
    }

    [TestMethod]
    [DataRow(RequestId, true)]
    [DataRow("01234567-89ab-cdef-0123-456789abcdef", true)]
    [DataRow("agtch_private_identifier", false)] [DataRow("req_short", false)] [DataRow("multiple", false)]
    public async Task TrackedStartKeepsOnlySafeDispositionAndOptInOperatorCorrelation(string header, bool allowed)
    {
        AgentJobFixture f = new();
        await f.SeedAsync();
        f.Gateway.EnableRestrictedProviderCorrelation = true;
        using RecordingHttpHandler handler = new((_, _) =>
        {
            HttpResponseMessage response = new(HttpStatusCode.Conflict) { Content = new StringContent(Credits) };
            response.Headers.TryAddWithoutValidation("x-request-id", header == "multiple" ? [RequestId, RequestId] : [header]);
            return Task.FromResult(response);
        });
        using HttpClient http = new(handler);
        RecordingLogger logger = new();
        WorkspaceAgentClient client = new(http, Options.Create(f.Gateway), new RecordingDelay(), f.Clock, logger);
        AgentJobFlow flow = new(f.Legacy.RegistrationDomains(), f.Legacy.GrantDomains(), f.Domains, client, f.Capabilities,
            Options.Create(f.Gateway), Options.Create(f.Settings), f.Clock);
        NativeJobFunctions entry = new(new(new ConflictCaller(f.Owner), flow, Options.Create(f.Gateway)));
        CallToolResult result = await entry.StartAsync(new() { Name = "start_agent_job" }, new FunctionBinding(f.Request), default);
        Assert.AreEqual("rejected", (string?)result.StructuredContent!["dispatch_state"]);
        string jobId = (string)result.StructuredContent["job_id"]!;
        var saved = await f.ReadAsync(jobId);
        Assert.AreEqual((int)GatewayError.InsufficientWorkspaceCredits, saved.LastErrorCode);
        Assert.AreEqual(1, handler.Bodies.Count);
        string text = ((TextContentBlock)result.Content.Single()).Text;
        Assert.IsFalse(text.Contains(header, StringComparison.Ordinal));
        Assert.IsFalse(JsonSerializer.Serialize(saved).Contains(header, StringComparison.Ordinal));
        var correlations = logger.Messages.Where(m => m.StartsWith("Restricted Workspace Agent correlation ", StringComparison.Ordinal)).ToList();
        Assert.AreEqual(allowed ? 1 : 0, correlations.Count);
        if (allowed) { Assert.IsTrue(correlations[0].EndsWith(" " + header, StringComparison.Ordinal)); }
        Assert.IsFalse(logger.Messages.Any(m => m.Contains("private-test-message", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task DiagnosticAfterEarlierAmbiguityDoesNotEraseUncertainty()
    {
        using RecordingHttpHandler handler = new((attempt, _) => Task.FromResult(attempt == 1
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            : new HttpResponseMessage(HttpStatusCode.Conflict) { Content = new StringContent(Credits) }));
        using HttpClient http = new(handler);
        GatewayFixture f = new();
        DispatchAgentResult result = await Client(http, f).DispatchAsync(Prepare(f), "synthetic", default);
        Assert.AreEqual(DispatchState.OutcomeUnknown, result.DispatchState);
        Assert.AreEqual(GatewayError.UpstreamOutcomeUnknown, result.ErrorCode);
        Assert.AreEqual(2, handler.Bodies.Count);
    }

    private sealed class Slow(CancellationTokenSource? caller) : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            caller?.Cancel();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
    }
    private sealed class Chunked(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }
    private sealed class ConflictCaller(CallerContext caller) : ICallerContextAccessor
    {
        public Task<CallerContext> GetAsync(ToolInvocationContext context, CancellationToken token) => Task.FromResult(caller);
    }
    private sealed class FunctionBinding(object request) : FunctionContext
    {
        private sealed class Binding(object request) : BindingContext
        {
            public override IReadOnlyDictionary<string, object?> BindingData { get; } = new Dictionary<string, object?>
            { ["context"] = JsonSerializer.Serialize(new { arguments = request }, GatewayJson.Options) };
        }
        public override BindingContext BindingContext { get; } = new Binding(request);
        public override string InvocationId => throw new NotSupportedException();
        public override string FunctionId => throw new NotSupportedException();
        public override TraceContext TraceContext => throw new NotSupportedException();
        public override Microsoft.Azure.Functions.Worker.RetryContext RetryContext => throw new NotSupportedException();
        public override IServiceProvider InstanceServices { get; set; } = null!;
        public override FunctionDefinition FunctionDefinition => throw new NotSupportedException();
        public override IDictionary<object, object> Items { get; set; } = new Dictionary<object, object>();
        public override IInvocationFeatures Features => throw new NotSupportedException();
    }
}
