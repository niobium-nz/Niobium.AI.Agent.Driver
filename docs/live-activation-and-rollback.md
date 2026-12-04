# Live activation and rollback

Use the approved TEST environment and recording procedure in the [live acceptance runbook](live-acceptance-runbook.md). Apply approved durable environment-specific settings through the existing deployment configuration. The ordinary deployment restores the execution defaults, so coordinate each feature push with the operator for any active trial. Production enablement requires a separate decision.

## Activation settings

Record each effective value from the deployed app and confirm storage, authentication, credential reference resolution and registry state before changing the next setting. Azure setting names have the `AgentGatewayOptions__` prefix unless specified otherwise below.

| Stage | Global `Enabled` | Tracked starts / access | Maintenance / host-disabled | Polling / parent | Other conditions |
| --- | --- | --- | --- | --- | --- |
| Protected baseline | false | false / false | false / true | false / false | Mandatory ingress and authorized health tested separately |
| Registry-only | true | false / false | false / true | false / false | No executable registration and grant combination |
| Store-only | true | true / true | false / true | false / false | Approved synthetic start and completion only |
| Observation | true | Approved trial / true | true / false | true / false | Inventory and configured bounds verified |
| Parent | true | Approved trial / true | true / false | Explicit decision / true | Exact expiring route, parent grant and reuse settings verified |
| Quiescent | As required for issued access | false / retain as needed | false / true | false / false | Stage 1 dispatch separately quiesced |

Tracked starts use `EnableTrackedJobs` and completion/result reads use `EnableTrackedJobAccess`. The worker requires `EnableJobMaintenance=true` plus `AzureWebJobs.MaintainAgentJobs.Disabled=false`. Its follow-up settings are `EnableProviderRunPolling` and `EnableParentContinuation`. Parent delivery also requires `AllowConversationReuse` on the gateway and matching parent registration, current authorization and route binding. An enabled timer can act on older eligible work, so verify its inventory and budget first.

## Graceful rollback

1. Confirm TEST scope, preserve the reviewed compatible reader/callback build, and record the deployed SHA, effective flags, counts and owners. Capture a safe reference to each pending, sending, unknown or held initial dispatch and notification. Record capability expiries and required signing versions privately.
2. Set `EnableTrackedJobs=false`, `EnableProviderRunPolling=false`, and `EnableParentContinuation=false` through the approved configuration path. Initially set `EnableJobMaintenance=false` and `AzureWebJobs.MaintainAgentJobs.Disabled=true`. Confirm all effective values and account for any execution already in flight.
3. Keep `Enabled=true` and `EnableTrackedJobAccess=true` for authorized callbacks and reads of issued jobs that still need access. Preserve the current writer grant and compatible result bindings for those jobs. Quiesce Stage 1 by a scoped conditional update to its dispatch permissions or registration, checking the current ETag and the intended WriteId snapshot. Preserve registrations and completion permissions required by issued callbacks.
4. Verify a new tracked start is denied, the timer is stopped, and no additional provider GET or parent POST occurs in the observation window. Use only the approved existing fixture to confirm authorized callback and retrieval still work. Preserve the result and tombstone after identical retries. Never repeat an uncertain external send with a new ID or reset its row state. Record who reconciles each unresolved outcome and whether deadline and retention work can resume.
5. Retain the stable identity key and relevant signing versions. Leave pending or uncertain records and deduplication tombstones in place. Remove unused grants or routes only through approved conditional updates once work depending on them is resolved. Verify exact-commit health and retained authorization after configuration settles.

Global disable is an emergency stop. It also stops completion and result access. Record the access impact, restore callback/read availability when approved, and keep the version-2-aware build for existing version-2 rows. The prior configuration snapshot and reviewed run identify the inverse changes. If an effect may already be external, suspend the affected path and assign reconciliation to the operator.

## TEST OAuth discovery scope

The reviewed configuration workflow uses the TEST deployment lock. It verifies protected health on the reviewed candidate and reads the seven default-off flags before touching `WEBSITE_AUTH_PRM_DEFAULT_WITH_SCOPES`. It confirms a private snapshot in `niobiumagents-kv-test` before writing. The `oauth-prm-rollback-<run>-<attempt>` reference identifies that snapshot. The workflow records the single verified scope under `oauth-prm-discovery-scope` only after live metadata and protected health pass. Subsequent TEST provisioning reads that entry and passes it to the shared Bicep module, including when the Function App needs to be recreated. [Configuration workflow](../.github/workflows/configure-test-oauth-scope.yml) · [Provisioning hook](../infra/scripts/SetAppSettings.ps1)

1. If protected health, flags or discovery verification fail after the write, the workflow restores the prior setting when the observed value still matches the attempted change. It also restores the prior setting when readback confirms the provisioning value could not be stored. If another operator has changed either value or Azure cannot determine the current state, the workflow reports the rollback reference for reconciliation.
2. For operator recovery, coordinate a TEST window and check the current deployed commit and setting. Have an authorized vault operator read the snapshot privately and set `oauth-prm-discovery-scope` to `disabled` to pause Bicep projection. Restore the exact `previous` value on the TEST app. A JSON `null` means remove only the discovery scope setting. An empty string means restore the setting with an empty value. Record the reference without recording the setting value.
3. Verify protected exact-commit health, anonymous denial and all seven disabled execution settings again after the app settles. Inspect the OAuth challenge separately. Restoring an earlier discovery value can also restore its earlier behavior. Record whether health and flags recovered and whether interactive OAuth still needs acceptance.

## Versioned TEST Entra OAuth discovery

The optional TEST profile serves the canonical MCP resource metadata at `/.well-known/oauth-protected-resource/runtime/webhooks/mcp`. It advertises Microsoft's `oauth21/2026-08` authorization server and the approved delegated dispatch scope. App Service and the gateway still validate signed Entra v2 access tokens. [Microsoft Entra MCP discovery and token validation](https://learn.microsoft.com/en-us/entra/agent-id/secure-mcp-server-with-entra-id)

1. Deploy the reviewed build with the profile off. Confirm the Azure default hostname matches the exact HTTPS MCP resource registered on the TEST Entra API. A recreated site with a different default hostname requires a separate discovery and registration review. Verify protected exact-commit health, anonymous denial, and the seven disabled execution controls. Record the prior TEST App Service authentication exclusions and discovery setting.
2. In the exact TEST Function App, add only the metadata path above to the App Service authentication exclusions. Keep authentication required on health and MCP. Set `oauth-prm-entra-profile` to `2026-08` in the TEST provisioning vault and set `TestOAuthDiscovery__UseVersionedEntra=true` on the reviewed deployment.
3. Read back the enabled flag. The deployment module merges existing app settings, so explicitly remove only `WEBSITE_AUTH_PRM_DEFAULT_WITH_SCOPES` after enabling the new route. Verify the old key is absent and rerun the reviewed TEST deployment so both runners check the exact commit with the new profile.
4. Verify anonymous HTTP 401 on MCP and health, protected exact-commit health, all seven disabled execution controls and HTTP 200 on the canonical metadata path. Removing the App Service setting removes its generated resource metadata hint. MCP clients discover the exact path-based well-known URI when the challenge has no hint. Verify discovery with the actual Niobium Workspace connector. Check that the live Microsoft metadata matches the advertised issuer and declares S256 and the existing client's token authentication method. Reconnect both TEST client accounts and verify the signed listing receipts before accepting. [MCP discovery requirements](https://modelcontextprotocol.io/specification/2025-11-25/basic/authorization#protected-resource-metadata-discovery-requirements) · [ChatGPT discovery](https://developers.openai.com/plugins/build/auth)
5. If verification fails, restore the prior profile value or use `disabled` when it was absent. Restore the saved App Service discovery scope, set the versioned runtime flag to `false`, and restore the earlier authentication exclusions. Verify the previous discovery, protected health, and disabled controls. The reviewed build provisions the explicit false value when the profile is disabled. Earlier builds can restore the App Service default setting, which must be removed again at the next versioned cutover.

## TEST caller settings and existing vault reference

The TEST operator can stage the issued workspace credential without sending its value through GitHub Actions. Record the reviewed caller settings as JSON in `gateway-caller-configuration` in `niobiumagents-kv-test`. The five fields are `tenantId`, `audience`, `allowedClientId`, `workspaceKey`, and `credentialAlias`. Use the verified TEST tenant and v2 API audience, the single approved delegated OAuth client, the internal workspace key, and the alias of the secret already in TEST Key Vault. The approved discovery scope must be `api://<audience>/AgentGateway.Dispatch` for this configuration.

The provisioning hook emits the five caller settings for `rg-niobium-agents-test`. It also sets `AgentGatewayCredentialReference__Alias` to the canonical alias and `AgentGatewayCredentialReference__Value` to a versionless reference to the existing secret. With this reference staged on the exact TEST app, the gateway authorizes only the approved client in `GatewayAuthenticationOptions__AllowedClientIds__0`. Verify that entry against the manifest and check the Key Vault reference resolution status from Azure. Check protected exact-commit health, anonymous denial, and all seven disabled execution controls after deployment. The global flag stays off during this staging step. Use a separately approved registry-only window for the live caller checks.

Record the prior caller settings and vault configuration version before staging. For rollback from the protected baseline, restore that vault configuration or write `disabled` if none existed. The deployment module retains omitted settings. Explicitly restore the saved value for each of the following settings on the exact TEST site, or remove that setting if it was absent in the saved state.

- `GatewayAuthenticationOptions__TenantId`
- `GatewayAuthenticationOptions__Audience`
- `GatewayAuthenticationOptions__AllowedClientIds__0`
- `GatewayAuthenticationOptions__RequiredScope`
- `AgentGatewayOptions__InternalWorkspaceKey`
- `AgentGatewayCredentialReference__Alias`
- `AgentGatewayCredentialReference__Value`

Compare the current values with the recorded staged state before applying that rollback. Deploy the reviewed TEST build again and verify the prior caller settings and reference state along with the disabled baseline. Retain the workspace credential for any already approved use and follow graceful rollback if the environment has issued jobs.

## TEST signed caller verification

Use only the reviewed TEST commit in an approved registry-only window. Before opening it, confirm protected exact-commit health, all seven disabled execution controls, an empty registration and grant registry, and the two approved Entra assignments. Agree on the rollback deadline and the operator who will restore the baseline.

Keep all seven execution controls disabled throughout the check. Set the five temporary fields in the `TestRegistryCallerVerification` configuration section together. Use a fresh 32-character GUID for `RunId`, fixed `OpensUtc` and `ExpiresUtc` timestamps in `yyyy-MM-ddTHH:mm:ssZ` format at most 15 minutes apart, and the distinct canonical `PrimaryPrincipal` and `SecondaryPrincipal` keys. Derive the keys from the approved TEST tenant, issuer, user object IDs and OAuth client. Keep the keys in the restricted operator session.

The exact TEST Function App permits only `list_agents` during the window. It validates the signed bearer and checks the caller against A and B before looking up grants. A grant row in the authorized caller's partition blocks the listing. A successful listing in the same active window emits `TEST registry caller verified` with the run marker and label `A` or `B`. Capture the two expected labels, empty results and times. Stop the window on an unexpected result. An expired or invalid window denies tool authorization, and a configured window conflicts with global execution enablement.

Verify all seven execution controls are disabled before clearing the five temporary settings. Confirm the same controls, empty registries and protected exact-commit health after rollback. Store outcome counts and labels in the restricted acceptance record.

## Verification

Use the isolated `AgentJobMaintenanceTests`, `AgentJobSecurityTests`, `AgentFollowUpTests` and real Table adapter tests for claims, retained state, result and callback access, retention and route revocation. Record this separately from actual TEST setting restoration, worker state and outstanding work in the [evidence record](live-acceptance-evidence.md).
