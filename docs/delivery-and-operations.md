# Delivery and operations

The existing delivery and independent-review policy remains in force. Do not merge or mark readiness from source inspection. The normal feature workflow restores/builds, compiles Bicep, runs policy/unit/Azurite/native-MCP tests, enforces unchanged coverage gates, and only then proceeds to the repository's existing test deployment and independent health verification. Production remains merge-gated. This work does not merge, publish a package or authorize live Workspace Agent execution.

Contracts and Core use project references and `IsPackable=false`. The pre-existing publish workflow also requires an explicit `PUBLISH_CONTRACTS=true` decision; enabling package publication requires a separate reviewed packaging change, not merely setting that variable.

## Activation and rollback

Ordinary IaC deployments restore execution flags to their disabled states. Make any approved TEST enablement durable through reviewed environment configuration. `gateway-auth.bicep` protects all paths. Coordinate the authenticated health workflow and actual OAuth enrollment before applying it. [Live acceptance runbook](live-acceptance-runbook.md)

Use the [graceful rollback procedure](live-activation-and-rollback.md#graceful-rollback) to pause tracked starts and optional follow-ups while retaining authorized access for issued work. Quiesce Stage 1 dispatch separately through a scoped conditional grant or registration update. An in-flight request may already be accepted. Preserve existing aliases and credential bindings through reconciliation. A channel or account change requires a new alias and an approved cutover.

Rotate a token only within the same approved account/channel scope and trusted credential alias. Review Key Vault reference resolution without printing the value. Unknown or unresolved aliases fail closed. Do not delete registry rows as a substitute for investigated rollback.

## Incident outcomes

| Outcome | Operator interpretation |
| --- | --- |
| `accepted` | Provider accepted submission; independently inspect the target's approved destination/run UI for completion. |
| `not_dispatched` | This invocation did not begin an upstream send; resolve the safe error category. |
| `rejected` | A definitive rejection was observed with no earlier uncertain attempt. Configuration failures need operator action. |
| `outcome_unknown` | A send may have been accepted. Do not change the ID or payload for a retry and do not claim non-execution. |

Correlate using the opaque event digest, target alias, outcome, attempts and duration. Do not add raw task, token, bearer, provider body or channel logging during diagnosis. There is no gateway status endpoint, result store, durable submission retry or recovery job in Stage 1. Escalate ambiguous results instead of introducing ad hoc polling/queues.

### Trigger conflicts (HTTP 409)

A rejected trigger is not an accepted run. Only an exact
`error.code=insufficient_workspace_credits` in the provider's error object identifies a
workspace-credit rejection. For that category, ask the workspace admin to review workspace
credits and spending settings. For other 409s, check that the agent is published and its API
channel is ready; do not conclude the balance is zero. See the
[Workspace Agents trigger contract](https://developers.openai.com/workspace-agents/trigger-runs#errors).

`dispatch_agent` returns the additive safe error code `insufficient_workspace_credits` only
when confirmed, otherwise the existing `upstream_configuration`; both rejections require
operator action, not another POST. A tracked start keeps the existing status wire shape:
inspect its restricted dispatch evidence for the category. A prior uncertain attempt still
makes the overall outcome unknown. An optional diagnostic read is limited to 4 KiB and one
second; malformed, late or unavailable details never change a definitive conflict into a retry.

The default operator event contains the opaque event hash and a finite reason, never the
provider body or arbitrary error codes. Where the telemetry destination is confirmed to
be access-controlled, an operator may opt into `AgentGatewayOptions__EnableRestrictedProviderCorrelation`
for support evidence. Only then can event 1501 (`RestrictedProviderCorrelation`) contain
a single validated upstream `x-request-id` (canonical UUID or `req_` and 32 hex digits).
Unrecognised formats are omitted, not guessed. Never enable this in shared/public logs or
copy restricted records into GitHub. No caller-visible response or job row contains this ID.
