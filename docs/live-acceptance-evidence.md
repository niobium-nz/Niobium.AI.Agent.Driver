# Live gateway acceptance evidence

Use the approved scope for live setup, feature deployment and agent execution. The current GitHub evidence verifies the protected TEST health transition. Azure operator readback and interactive workspace evidence remain pending. See the [runbook](live-acceptance-runbook.md) and [rollback procedure](live-activation-and-rollback.md).

## Repository and deployed-health baseline

| Check | Status | Expected and observed evidence |
| --- | --- | --- |
| Reviewed workflow on `main` | PASS | Protected `main` is `1f1100d48f5439835b0a56a38970b3d98e92da29`. PR #9 staged the reviewed workflow and PR #8 adopted it and removed the temporary pin. The squash-merge trees match the approved heads `621ab42b1cc9e25c1499ab97a10ed0160162534b` and `a9190df0754b8b01435ef1b1ac87470651fe666d`, respectively, and both PRs have zero unresolved inline threads. The active ruleset still requires `Test deployment verified` and has an empty bypass list. [PR #9 exact-head approval](https://github.com/niobium-nz/Niobium.AI.Agent.Driver/pull/9#pullrequestreview-6110505401) · [PR #8 exact-head approval](https://github.com/niobium-nz/Niobium.AI.Agent.Driver/pull/8#pullrequestreview-6110716742) · [Active ruleset](https://github.com/niobium-nz/Niobium.AI.Agent.Driver/rules/27841451) |
| Protected TEST health | PASS | Run `46404424343` attempt 5 finished at `2026-11-30T13:30:42Z` for `210c4fcdd4b5c5f102d008cc069a7460dd5616a4`. The deployed feature tree matches `main`. Both jobs logged `TEST_HEALTH_AUTH_MODE=required` and verified the Entra v2 audience, verifier identity and application-only `Gateway.Health.Read` role. Both exact-commit checks succeeded. The verifier requires authenticated HTTP 200 with `ready` at that SHA and anonymous HTTP 401 or 403. The independent harness used immutable `main` at `1f1100d48f5439835b0a56a38970b3d98e92da29`. The required status succeeded on the feature head. [Candidate](https://github.com/niobium-nz/Niobium.AI.Agent.Driver/actions/runs/46404424343/job/141883432767) · [Independent](https://github.com/niobium-nz/Niobium.AI.Agent.Driver/actions/runs/46404424343/job/141883431230) · [Readiness](https://github.com/niobium-nz/Niobium.AI.Agent.Driver/actions/runs/46429136606) |
| Production release disposition | PASS | PR #9 and PR #8's production jobs were cancelled with zero recorded steps. Both transition package jobs were skipped. The latest verified production commit remains `65a18b9c14e3b1f1b3bc690f4bc6945e35712d08` from the previous GET-only check. The production operator owns effective flag readback. [First cancelled job](https://github.com/niobium-nz/Niobium.AI.Agent.Driver/actions/runs/46400701788/job/141786117778) · [Second cancelled job](https://github.com/niobium-nz/Niobium.AI.Agent.Driver/actions/runs/46403112238/job/141794390491) · [Production baseline](https://github.com/niobium-nz/Niobium.AI.Agent.Driver/actions/runs/45350253675) |

The health outcome comes from the exact job logs and the success conditions in `scripts/read-only-deployment.py`. The independent health artifact is `15383366640`. The GitHub-listed SHA-256 is `e40ae31259d9c12546e76a5ffc042e19fd245ad5b82991dea7e1e43ef146badd`. Preserve the artifact reference and record portal and interactive evidence separately. [Workflow artifacts](https://github.com/niobium-nz/Niobium.AI.Agent.Driver/actions/runs/46404424343/attempts/5)

## Historical PR #6 and scaffold baseline

The initial snapshot on 24 November 2026 used the GitHub maintainer connection, local TEST fixtures and read-only health requests to the ARM-resolved origins.

| Check | Status | Expected and observed evidence |
| --- | --- | --- |
| GitHub baseline | PASS | Protected default branch `main` is `0072ad0631cc58b1c80c90a011a4e5404c1452a0`. PR #6 is merged. Its base was `a2b701b9e98f500092a27ac2ac8acaef2ce4ca44` and head was `b27461c32b4f5480ec1dafc7aecb3b1ce5ff1fcd`. Git verified that the tested head tree equals the merged tree. [PR #6](https://github.com/niobium-nz/Niobium.AI.Agent.Driver/pull/6) |
| PR review and eligibility | PASS | GitHub recorded eligible independent approval on the exact head and zero unresolved threads. The historical short-retention finding is resolved. Code and security reviews completed on the final head. The code summary reports zero findings. The security summary records completion. The exact-head deployment and separate readiness run succeeded. [Review summary](https://github.com/niobium-nz/Niobium.AI.Agent.Driver/pull/6#issuecomment-7097792443) · [Approval](https://github.com/niobium-nz/Niobium.AI.Agent.Driver/pull/6#pullrequestreview-6021681087) · [Readiness](https://github.com/niobium-nz/Niobium.AI.Agent.Driver/actions/runs/45164371090) |
| PR #6 TEST scaffold health | PASS | The candidate and independent GET checks expected `b27461c32b4f5480ec1dafc7aecb3b1ce5ff1fcd`. The independent check from immutable base `a2b701b9e98f500092a27ac2ac8acaef2ce4ca44` completed at 2026-11-23 11:38:05 UTC with that commit ready. Artifact `14814744808` matched its GitHub SHA-256 and reports `deployed_commit=true`. The combined test gate passed at 11:38:10 UTC. [TEST run](https://github.com/niobium-nz/Niobium.AI.Agent.Driver/actions/runs/45164365763) |
| PR #6 production scaffold health | PASS | The approved production GET expected `0072ad0631cc58b1c80c90a011a4e5404c1452a0` and verified it ready. The production job completed at 2026-11-23 12:32:22 UTC. Artifact `14819490701` matched its GitHub SHA-256 and reports `deployed_commit=true`. [Production run](https://github.com/niobium-nz/Niobium.AI.Agent.Driver/actions/runs/45174560405) |
| Direct Cloud probe at initial inspection | BLOCKED | The two GET `/health` calls to the ARM-derived origins received HTTP CONNECT 403 from Cloud egress. The workflow evidence above records the later protected TEST and production baselines. |

The historical test run reported 129 .NET unit tests, 10 local integration tests, 20 Node tests, 29 Python tests and 95.93% authored application coverage for PR #6's head. The TEST and production artifacts above record exact-commit scaffold health. [Exact-head workflow results](https://github.com/niobium-nz/Niobium.AI.Agent.Driver/pull/6)

## Effective configuration and outstanding work

The checked-in deployment defaults match in the current verified TEST and production trees. Actual values, portal overrides and the outstanding job inventory are **BLOCKED** for both environments pending an authorized Azure read. The TEST runner's observed health mode is `required`.

| Setting | Source default |
| --- | --- |
| `AgentGatewayOptions__Enabled` | false |
| `AgentGatewayOptions__EnableTrackedJobs` / `AgentGatewayOptions__EnableTrackedJobAccess` | false / false |
| `AgentGatewayOptions__EnableJobMaintenance` / `AzureWebJobs.MaintainAgentJobs.Disabled` | false / true |
| `AgentGatewayOptions__EnableProviderRunPolling` / `AgentGatewayOptions__EnableParentContinuation` | false / false |
| `AgentGatewayOptions__AllowConversationReuse` | false application default |
| Ordinary application tables | `AgentRegistration` and `AgentGrant` |
| CORS and native MCP key | Empty CORS origin list, credentialed CORS off, default native key enforcement |

GitHub can read the repository, runs, deployments evidenced by workflow jobs and artifacts, and review decisions. The assigned independent reviewer has write permission. Azure CLI is available for isolated compilation. This Cloud task has no bound Azure/Entra identity or secret, its enforced network policy has no live ingress or portal grants, and this chat offers no interactive desktop control for the ChatGPT workspace. The existing workflow's Azure federated login was verified from the run and belongs to that workflow. There were zero live mutations, new job submissions, provider observations or parent notifications in this activity. Pre-existing jobs and notification disposition remain unknown. The TEST operator owns their inventory and reconciliation, including preservation of the stable identity key and signing versions required by outstanding capabilities.

## Live gate record

The latest live TEST deployment is `210c4fcdd4b5c5f102d008cc069a7460dd5616a4`. For the next live observation, capture the deployed SHA, effective flags, approved scope, actor role, UTC timestamp, sanitized action and observation, evidence reference, resolution owner and cleanup outcome.

| Gate | Status | Expected observation | Actual observation and remaining owner |
| --- | --- | --- | --- |
| 1a. Protected health | PASS | Authorized ready at the exact SHA, anonymous denial and immutable independent verification. | Run `46404424343` attempt 5 proved both health checks at the exact deployed SHA in `required` mode. The TEST operator owns repeat verification after changes. |
| 1b. Interactive ChatGPT OAuth | BLOCKED | Actual connector sign-in, resource and redirect match, tenant and audience validation, delegated consent and refresh. | The Entra and workspace operators need access to the intended TEST connection and must confirm the approved user assignment and connector configuration. The owner handles any remaining client secret entry directly in the connector. |
| 2. Ingress, delegated caller and six tools | BLOCKED | Every approved ingress rejects missing, spoofed or invalid identity. Verified A/B principals remain distinct. Six tools are advertised, and read-only listing uses the validated caller. | The TEST connector exposed all six tools and the disabled-baseline read returned `gateway_disabled`. The TEST and workspace operators own flag readback, the approved registry-only window and the remaining ingress and caller checks. |
| 3. Storage, keys, registration and grants | NOT RUN | Approved application storage and runtime/operator roles, resolved Key Vault references and conditional version-2 configuration. | The Azure operator verifies effective settings, inventory and authorization before staging approved application resources and exact grants. |
| 4. Store-only A/B result | NOT RUN | Approved A starts one harmless job. B submits the expected arithmetic result and marker. The initiating connection retrieves it and negative grants fail. | Live prerequisites and a bounded execution approval are outstanding. The workspace owner and TEST operator own publication, grants and the trial. |
| 5. Provider observation | NOT RUN | A separate approved fixture has a matching run ID and bounded GET observations. Provider state leaves the business result intact. | Pending the store-only gate and explicitly approved worker inventory, budget and trial. TEST operator. |
| 6. Exact parent conversation | NOT RUN | The timer submits a result-ready event to the bound API conversation. The originating connection reads the matching stored result. | Pending the preceding gates, approved API conversation binding and a separate execution budget. Workspace owner and TEST operator. |
| 7. Platform privacy and live rollback | NOT RUN | Ingested synthetic controls show no sensitive task, result, token, capability or provider body capture. Live rollback stops new sends and preserves access and state for issued work. | The isolated lifecycle checks are below. Live telemetry queries, effective flag verification and existing job disposition need approved Azure monitoring and operator access. |

### Connected TEST app read

At `2026-11-30T13:36:41Z`, the latest verified TEST deployment was `210c4fcdd4b5c5f102d008cc069a7460dd5616a4`. The connected app exposed `list_agents`, `dispatch_agent`, `start_agent_job`, `submit_job_result`, `get_job_status` and `get_job_result`. A single read-only `list_agents` call returned `gateway_disabled`, the expected result with `AgentGatewayOptions__Enabled=false`. The Driver checks that flag before it validates the bearer. This establishes command reachability through the connector. Interactive sign-in, application caller validation and connection isolation still require their own evidence. [Caller adapter](../src/Niobium.AI.Agent.Driver.Server/Security/McpCallerContextAdapter.cs)

Before a positive listing, the TEST operator confirms effective flags, the native key policy, an approved registry-only window and the current job inventory. Verify that no registration and grant combination can dispatch, that tracked starts and access remain off, and that maintenance and the timer are off. The approved change must include restoration of the disabled baseline and protected health. [Registry-only settings](live-activation-and-rollback.md#activation-settings)

The candidate deployment test reads back the seven explicit default-off execution settings on the Driver TEST Function App after provisioning. It uses the deployment runner's Azure login and writes only the selected setting names and states into the test report under `artifacts/deployed`. The result records the baseline for that deployment. Azure authentication policy, native key enforcement and grant inventory still need their operator checks. [Deployment test](../src/Niobium.AI.Agent.Driver.Deployment.Tests/TestExecutionSettingsTests.cs)

## Source and isolated verification

The isolated snapshot below was recorded on `c3384d33745df758710d078484825fcf84b1bd32` during PR #7 preparation. The latest protected TEST workflow also passed source, local integration and coverage checks. [Latest build](https://github.com/niobium-nz/Niobium.AI.Agent.Driver/actions/runs/46404424343/job/141883432287)

| Proof class | Status | Expected and observed result |
| --- | --- | --- |
| Source build and unit tests | PASS | Release solution build and standalone Deployment.Tests restore/build succeeded. 131 unit tests passed with zero failures or skips. The new tests cover a signed token with a differing audience and an app-only role without a delegated scope. Existing obsolete MCP schema-overload warnings remain visible. |
| Operator scripts and delivery policy | PASS | 33 Python tests and 20 Node tests passed. Negative coverage includes public health under authenticated mode, missing health credential, missing native key, unsafe CORS, incomplete discovery, inconsistent result text and reusing a session without a bearer. |
| Local real Table adapter | PASS | All 10 integration tests passed with zero failures or skips, using the pinned Azurite 3.35.0 fixture. They exercised ETags, WriteId reconciliation, competing claims, atomic result and notification state, immutable routes, unknown outcomes and physical payload removal. |
| Local native transport | PASS | The isolated Functions Core Tools 4.17.0 host negotiated MCP 2025-06-18, advertised exactly six tools with the expected schema fields and returned consistent disabled tool results. The wire log reports `mode=local-disabled-only`. |
| Authored line coverage | PASS | Combined 1,486 / 1,549 lines (95.93%). Contracts 100.00%, Core 98.46%, Server 90.17%. The existing 90% combined / 80% per-module check passed. |
| Standalone mandatory authentication Bicep | PASS | Azure CLI 2.93.0 and Bicep 0.49.2 compiled `infra/gateway-auth.bicep`. The single-public-cloud issuer warning remains visible. |
| Main infrastructure Bicep | BLOCKED | Running the existing build command reached AVM OCI module restore and received proxy 403. The infrastructure matches the verified PR #6 tree. Repeat full compilation in the approved feature workflow. |
| Rollback in isolated tests | PASS | Existing flow, maintenance and real-adapter tests verified pausing starts while retaining completion/read access, inert disabled maintenance and safe deadline-only maintenance, fenced claims, retention and holding uncertain sends. No live flags or outstanding live records were changed or certified by this test class. |

Executed in the feature worktree with .NET SDK 10.0.403, Node 24.19.0, Python 3.12 and PowerShell 7.7.0. The initial integration run passed the native wire assertions and timed out on the subsequent npm launcher version check. The successful rerun used the digest-verified official 4.17.0 release with npm's prepared cache in offline mode. The fixture and its timeouts were unchanged. The temporary local npm setting was removed after the run.

```sh
dotnet restore Niobium.AI.Agent.Driver.slnx --nologo
dotnet build Niobium.AI.Agent.Driver.slnx --configuration Release --no-restore --nologo
dotnet restore src/Niobium.AI.Agent.Driver.Deployment.Tests/Niobium.AI.Agent.Driver.Deployment.Tests.csproj --nologo
dotnet build src/Niobium.AI.Agent.Driver.Deployment.Tests/Niobium.AI.Agent.Driver.Deployment.Tests.csproj --configuration Release --no-restore --nologo
dotnet test --project src/Niobium.AI.Agent.Driver.Server.Tests/Niobium.AI.Agent.Driver.Server.Tests.csproj --configuration Release --no-build --no-restore --coverage --coverage-output-format cobertura --coverage-output coverage.cobertura.xml --results-directory artifacts/unit --report-trx
dotnet test --project src/Niobium.AI.Agent.Driver.Integration.Tests/Niobium.AI.Agent.Driver.Integration.Tests.csproj --configuration Release --no-build --no-restore --coverage --coverage-output-format cobertura --coverage-output coverage.cobertura.xml --results-directory artifacts/local-integration --report-trx
python3 scripts/check-coverage.py artifacts/unit/coverage.cobertura.xml artifacts/local-integration/coverage.cobertura.xml
node --test scripts/delivery-policy.test.cjs
python3 -m unittest discover -s scripts -p 'test_*.py'
az bicep build --file infra/gateway-auth.bicep --outfile /workspace/scratch/driver-acceptance-tools/driver-auth.json
az bicep build --file infra/main.bicep --outfile /workspace/scratch/driver-acceptance-tools/driver-infra.json
git diff 0072ad0 --check
```

Local TRX and Cobertura results are under `artifacts/unit` and `artifacts/local-integration`. Sanitized loopback transport output is under `artifacts/compatibility/<run-id>/mcp-wire.stdout.log`. Live rollback and platform privacy remain the separate Gate 7 record above.

## Owner authorization and remaining setup

1. Provide a scoped route to TEST ingress, approved Entra and ChatGPT access, and the Azure settings, storage and telemetry reader role. Use a restricted sanitized operator export where that can establish read-only settings, including production flags.
2. Confirm the Entra and workspace owners, actual issuer/resource/client and permitted TEST principals. Complete interactive OAuth with a zero agent-execution budget. Reuse the verified app-only health verifier and required workflow.
3. Approve the TEST storage and Key Vault staging, workspace publications and connections, scoped grants, retention and exact parent route. Record the sequence, operator, time window, attempt and cost ceilings, permitted retries and stop conditions. Use the approved secret mechanism for acquisition and projection.

The authorized workflow transition used default-off execution settings. The latest compatible recovery candidate is `210c4fcdd4b5c5f102d008cc069a7460dd5616a4` in `required` mode. Before the next change, confirm the actual TEST settings and approved window. If recovery is needed, redeploy the approved baseline, preserve the compatible authentication policy and verifier mode, and verify exact-commit protected health and effective flags. Record exact-head tests and independent approval on any delivery PR. [Recovery run](https://github.com/niobium-nz/Niobium.AI.Agent.Driver/actions/runs/46404424343)

Live gates still require actual access, role assignments, scoped configuration and budget inputs. See the [owner configuration guide](live-owner-configuration.md) for the ordered steps and choices. Production activation remains a separate decision.
