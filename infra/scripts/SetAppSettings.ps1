param(
	[string]$OutputPath = "infra/main.bicepparam",
	[string]$BackupPath = "$OutputPath.backup"
)

$prefix = 'APPSETTING_'
$generatedBlockStart = '// BEGIN GENERATED APP SETTINGS'
$generatedBlockEnd = '// END GENERATED APP SETTINGS'

if (-not (Test-Path -LiteralPath $OutputPath -PathType Leaf)) {
	throw "Bicep parameters file '$OutputPath' does not exist."
}

if (-not (Test-Path -LiteralPath $BackupPath)) {
	Copy-Item -LiteralPath $OutputPath -Destination $BackupPath
	Write-Host "Backed up Bicep parameters file to '$BackupPath'."
}

$content = Get-Content -Raw -LiteralPath $OutputPath
$generatedBlockPattern = "(?ms)\r?\n?$([regex]::Escape($generatedBlockStart)).*?$([regex]::Escape($generatedBlockEnd))\r?\n?"
$content = [regex]::Replace($content, $generatedBlockPattern, '')

if ($content -match '(?m)^\s*param\s+appSettings\s*=') {
	throw "Bicep parameters file '$OutputPath' already defines 'appSettings' outside the generated block."
}

function Read-TestProvisioningValue([string]$VaultName, [string]$SecretName) {
	$result = & az keyvault secret show --vault-name $VaultName --name $SecretName --query value --output tsv --only-show-errors 2>&1
	$value = $result -join "`n"
	if ($LASTEXITCODE -eq 0) {
		return $value
	}
	if ($value -match '(?m)(^ERROR: \(SecretNotFound\)|^Code: SecretNotFound\s*$)') {
		return $null
	}
	throw "Could not read the approved TEST provisioning setting '$SecretName'."
}

# Read the reviewed values from TEST Key Vault so a later feature deployment can restore them.
# The running app may be absent or its settings may have drifted.
$testOAuthScope = ''
$useVersionedTestOAuth = $false
$testCallerSettings = [ordered]@{}
if ($env:AZURE_ENV_NAME -ceq 'test' -and $env:AZURE_RESOURCE_GROUP -ceq 'rg-niobium-agents-test') {
	$testVault = 'niobiumagents-kv-test'
	$vault = & az keyvault list --resource-group $env:AZURE_RESOURCE_GROUP --query "[?name=='$testVault'].name | [0]" --output tsv --only-show-errors 2>$null
	if ($LASTEXITCODE -ne 0 -or ($vault -and $vault -cne $testVault)) {
		throw 'Could not resolve the Driver TEST provisioning vault.'
	}
	if ($vault) {
		$scopeText = Read-TestProvisioningValue $testVault 'oauth-prm-discovery-scope'
		if ($null -ne $scopeText -and $scopeText -cne 'disabled') {
			if ($scopeText -cnotmatch '\A(?:api|https)://[A-Za-z0-9][A-Za-z0-9._~:/%+-]{0,2047}/AgentGateway\.Dispatch\z' -or
				$content -match '(?m)^\s*param\s+testOAuthDiscoveryScope\s*=') {
				throw 'The TEST OAuth discovery input is invalid or already defined.'
			}
			$testOAuthScope = $scopeText
		}

		$callerText = Read-TestProvisioningValue $testVault 'gateway-caller-configuration'
		if ($null -ne $callerText -and $callerText -cne 'disabled') {
			try {
				$caller = ConvertFrom-Json -InputObject $callerText -AsHashtable -NoEnumerate -ErrorAction Stop
			} catch {
				throw 'The approved TEST caller configuration is not valid JSON.'
			}
			$guidPattern = '\A[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}\z'
			$aliasPattern = '\A[a-z0-9][a-z0-9-]{0,63}\z'
			if ($caller -isnot [System.Collections.IDictionary] -or $caller.Count -ne 5 -or
				$caller.tenantId -isnot [string] -or $caller.tenantId -notmatch $guidPattern -or
				$caller.audience -isnot [string] -or $caller.audience -notmatch $guidPattern -or
				$caller.allowedClientId -isnot [string] -or $caller.allowedClientId -notmatch $guidPattern -or
				$caller.workspaceKey -isnot [string] -or $caller.workspaceKey -cnotmatch $aliasPattern -or
				$caller.credentialAlias -isnot [string] -or $caller.credentialAlias -cnotmatch $aliasPattern) {
				throw 'The approved TEST caller configuration must contain three GUIDs and two valid aliases.'
			}
			if ($caller.tenantId -ine $env:AZURE_TENANT_ID -or
				$testOAuthScope -ine "api://$($caller.audience)/AgentGateway.Dispatch") {
				throw 'The approved TEST caller configuration does not match the deployment tenant and discovery scope.'
			}

			$oauthProfile = Read-TestProvisioningValue $testVault 'oauth-prm-entra-profile'
			if ($null -ne $oauthProfile -and $oauthProfile -cne 'disabled') {
				if ($oauthProfile -cne '2026-08' -or $content -match '(?m)^\s*param\s+useTestVersionedOAuthDiscovery\s*=') {
					throw 'The versioned TEST Entra discovery input is invalid or already defined.'
				}
				$useVersionedTestOAuth = $true
			}

			$testCallerSettings = [ordered]@{
				GatewayAuthenticationOptions__TenantId = $caller.tenantId.ToLowerInvariant()
				GatewayAuthenticationOptions__Audience = $caller.audience.ToLowerInvariant()
				GatewayAuthenticationOptions__AllowedClientIds__0 = $caller.allowedClientId.ToLowerInvariant()
				GatewayAuthenticationOptions__RequiredScope = 'AgentGateway.Dispatch'
				AgentGatewayOptions__InternalWorkspaceKey = $caller.workspaceKey
				# App Service setting names cannot include the hyphens allowed in credential aliases.
				AgentGatewayCredentialReference__Alias = $caller.credentialAlias
				AgentGatewayCredentialReference__Value = "@Microsoft.KeyVault(SecretUri=https://$($testVault).vault.azure.net/secrets/AgentGatewayOptions--CredentialAliases--$($caller.credentialAlias)/)"
			}
		}
	}
}

$environmentVariables = Get-ChildItem Env: |
	Where-Object { $_.Name.StartsWith($prefix, [System.StringComparison]::OrdinalIgnoreCase) } |
	Where-Object { -not [string]::IsNullOrWhiteSpace($_.Name.Substring($prefix.Length)) } |
	Sort-Object Name

$lines = [System.Collections.Generic.List[string]]::new()
$lines.Add($generatedBlockStart)
$lines.Add('param appSettings = [')

foreach ($environmentVariable in $environmentVariables) {
	$runtimeSettingName = $environmentVariable.Name.Substring($prefix.Length) -ireplace '^KV_', ''
	if ($runtimeSettingName -ieq 'TestOAuthDiscovery__UseVersionedEntra' -or
		($useVersionedTestOAuth -and $runtimeSettingName -ieq 'WEBSITE_AUTH_PRM_DEFAULT_WITH_SCOPES')) {
		throw 'A runner input conflicts with the TEST-only discovery mode.'
	}
	if ($testCallerSettings.Count -gt 0 -and (
		$testCallerSettings.Contains($runtimeSettingName) -or
		$runtimeSettingName -ilike 'GatewayAuthenticationOptions__AllowedClientIds__*' -or
		$runtimeSettingName -ilike 'AgentGatewayOptions__CredentialAliases__*')) {
		throw 'A runner input conflicts with the approved TEST caller configuration.'
	}
	$settingName = $environmentVariable.Name.Substring($prefix.Length).Replace('\', '\\').Replace("'", "\'")
	$environmentVariableName = $environmentVariable.Name.Replace('\', '\\').Replace("'", "\'")

	Write-Host "Resolved deployment setting '$settingName' from source '$($environmentVariable.Name)'."
	$lines.Add('{0}{{' -f '  ')
	$lines.Add("    name: '$settingName'")
	if ($settingName.StartsWith('KV_', [System.StringComparison]::OrdinalIgnoreCase)) {
		# Bicep needs only the name to build the Key Vault reference. The postprovision hook
		# reads the actual value from the runner, so it must not enter deployment parameters.
		$lines.Add("    value: ''")
	}
	else {
		$lines.Add("    value: readEnvironmentVariable('$environmentVariableName')")
	}
	$lines.Add('  }')
}

foreach ($setting in $testCallerSettings.GetEnumerator()) {
	$lines.Add('  {')
	$lines.Add("    name: '$($setting.Key)'")
	$lines.Add("    value: '$($setting.Value)'")
	$lines.Add('  }')
}

$lines.Add(']')
if ($testOAuthScope) {
	$lines.Add("param testOAuthDiscoveryScope = '$testOAuthScope'")
}
if ($useVersionedTestOAuth) {
	$lines.Add('param useTestVersionedOAuthDiscovery = true')
}
$lines.Add($generatedBlockEnd)

$trimmedContent = $content.TrimEnd("`r", "`n")
$updatedContent = "$trimmedContent`r`n`r`n$($lines -join "`r`n")`r`n"
[System.IO.File]::WriteAllText((Convert-Path -LiteralPath $OutputPath), $updatedContent, [System.Text.UTF8Encoding]::new($false))

Write-Host "Updated Bicep parameters at '$OutputPath' with $($environmentVariables.Count + $testCallerSettings.Count) generated app setting reference(s)."
