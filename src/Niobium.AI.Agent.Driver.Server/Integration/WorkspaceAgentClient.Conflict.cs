using System.Text.Json;
using Microsoft.Extensions.Logging;
using Niobium.AI.Agent.Driver.Contracts;

namespace Niobium.AI.Agent.Driver.Server.Integration;

public sealed partial class WorkspaceAgentClient
{
    private async Task<GatewayError> DiagnoseConflictAsync(HttpResponseMessage response, string eventHash, CancellationToken token)
    {
        GatewayError reason = GatewayError.UpstreamConfiguration;
        try
        {
            using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(1));
            using JsonDocument document = await ReadBoundedJsonAsync(response.Content, deadline.Token, 4096);
            RequireObject(document.RootElement);
            if (document.RootElement.TryGetProperty("error", out JsonElement error))
            {
                RequireObject(error);
                if (Text(error, "code") == "insufficient_workspace_credits")
                { reason = GatewayError.InsufficientWorkspaceCredits; }
            }
        }
        catch (Exception) { /* Empty, malformed, oversized or unavailable: the original rejection still stands. */ }

        try
        {
            logger.LogInformation("Workspace Agent trigger conflict {EventHash} {Reason}", eventHash, reason);
            if (settings.Value.EnableRestrictedProviderCorrelation
                && response.Headers.TryGetValues("x-request-id", out IEnumerable<string>? values)
                && values.Take(2).ToArray() is [string id] && IsRequestId(id))
            {
                logger.LogInformation(new EventId(1501, "RestrictedProviderCorrelation"),
                    "Restricted Workspace Agent correlation {EventHash} {ProviderRequestId}", eventHash, id);
            }
        }
        catch (Exception) { /* Diagnostic sinks must not turn a definitive rejection into a retry. */ }
        return reason;
    }

    private static bool IsRequestId(string id) =>
        (id.Length == 36 && id.StartsWith("req_", StringComparison.Ordinal) && id.AsSpan(4).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0)
        || (id.Length == 36 && Guid.TryParseExact(id, "D", out _));
}
