"""Exercise the generic deployment hooks with synthetic runner settings and no cloud calls."""
import json
import os
from pathlib import Path
import subprocess
import tempfile
import unittest


ROOT = Path(__file__).resolve().parents[1]
TEST_SCOPE = "api://synthetic-resource/AgentGateway.Dispatch"
TEST_TENANT = "11111111-1111-1111-1111-111111111111"
TEST_CALLER = {
    "tenantId": TEST_TENANT,
    "audience": "22222222-2222-2222-2222-222222222222",
    "allowedClientId": "33333333-3333-3333-3333-333333333333",
    "workspaceKey": "synthetic-test",
    "credentialAlias": "synthetic--credential",
}
TEST_CALLER_SCOPE = f"api://{TEST_CALLER['audience']}/AgentGateway.Dispatch"
FAKE_SCOPE_CLI = r"""
function global:az {
    $global:LASTEXITCODE = 0
    Add-Content -LiteralPath $env:FAKE_AZ_LOG -Value ($args -join ' ')
    if ($args[1] -eq 'list') {
        Write-Output 'niobiumagents-kv-test'
    } else {
        switch ($args[6]) {
            'oauth-prm-discovery-scope' {
                if ($env:FAKE_AZ_ERROR) {
                    $global:LASTEXITCODE = 1
                    Write-Output "ERROR: ($env:FAKE_AZ_ERROR) synthetic failure"
                } else {
                    Write-Output $env:FAKE_AZ_SCOPE
                }
            }
            'gateway-caller-configuration' {
                if ($env:FAKE_AZ_CALLER) {
                    Write-Output $env:FAKE_AZ_CALLER
                } else {
                    $global:LASTEXITCODE = 1
                    Write-Output "ERROR: (SecretNotFound) synthetic caller configuration missing"
                }
            }
            'oauth-prm-entra-profile' {
                if ($env:FAKE_AZ_OAUTH_PROFILE) {
                    Write-Output $env:FAKE_AZ_OAUTH_PROFILE
                } else {
                    $global:LASTEXITCODE = 1
                    Write-Output "ERROR: (SecretNotFound) synthetic Entra profile missing"
                }
            }
            default { throw 'Unexpected Key Vault value requested' }
        }
    }
}
& $env:HOOK_SCRIPT -OutputPath $env:PARAMETER_FILE
"""


class AppSettingsTests(unittest.TestCase):
    def generate(self, path, settings):
        environment = {name: value for name, value in os.environ.items()
                       if not name.upper().startswith("APPSETTING_") and name.upper() != "AZURE_ENV_NAME"}
        environment.update(settings)
        return subprocess.run(
            ["pwsh", "-NoLogo", "-NoProfile", "-NonInteractive", "-File",
             str(ROOT / "infra/scripts/SetAppSettings.ps1"), "-OutputPath", str(path)],
            env=environment, text=True, capture_output=True, check=True)

    def test_vault_settings_pass_only_names_while_plain_settings_keep_environment_references(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "main.bicepparam"
            original = "using 'main.bicep'\n"
            path.write_text(original)
            result = self.generate(path, {
                "APPSETTING_KV_STORAGETABLEOPTIONS__KEY": "synthetic-storage-secret",
                "APPSETTING_KV_ARBITRARY__SECRET": "synthetic-other-secret",
                "APPSETTING_SERVICE_NAME": "synthetic-service",
                "UNRELATED": "ignored",
            })
            generated = path.read_text()
            for name in ["KV_STORAGETABLEOPTIONS__KEY", "KV_ARBITRARY__SECRET"]:
                self.assertIn(f"name: '{name}'\n    value: ''", generated)
                self.assertNotIn(f"readEnvironmentVariable('APPSETTING_{name}')", generated)
            self.assertIn("value: readEnvironmentVariable('APPSETTING_SERVICE_NAME')", generated)
            self.assertNotIn("UNRELATED", generated)
            for value in ["synthetic-storage-secret", "synthetic-other-secret", "synthetic-service"]:
                self.assertNotIn(value, generated + result.stdout + result.stderr)
            self.assertEqual(Path(str(path) + ".backup").read_text(), original)

    def test_vault_prefixes_are_case_insensitive_throughout_parameter_generation(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "main.bicepparam"
            path.write_text("using 'main.bicep'\n")
            settings = {
                "APPSETTING_kv_LOWER__SECRET": "synthetic-lowercase-secret",
                "AppSetting_kV_MIXED__SECRET": "synthetic-mixed-case-secret",
            }
            result = self.generate(path, settings)
            generated = path.read_text()
            for name, value in settings.items():
                setting_name = name[len("APPSETTING_"):]
                self.assertIn(f"name: '{setting_name}'\n    value: ''", generated)
                self.assertNotIn(f"readEnvironmentVariable('{name}')", generated)
                self.assertNotIn(value, generated + result.stdout + result.stderr)

    def test_regeneration_replaces_settings_and_keeps_original_backup(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "main.bicepparam"
            original = "using 'main.bicep'\n"
            path.write_text(original)
            self.generate(path, {"APPSETTING_KV_OLD__SECRET": "synthetic-old"})
            self.generate(path, {"APPSETTING_KV_NEW__SECRET": "synthetic-new"})
            generated = path.read_text()
            self.assertEqual(generated.count("param appSettings = ["), 1)
            self.assertNotIn("OLD__SECRET", generated)
            self.assertIn("name: 'KV_NEW__SECRET'\n    value: ''", generated)
            self.assertEqual(Path(str(path) + ".backup").read_text(), original)

    def test_clear_restores_original_parameter_file(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "main.bicepparam"
            original = "using 'main.bicep'\n"
            path.write_text(original)
            self.generate(path, {"APPSETTING_KV_SOME__SECRET": "synthetic-value"})
            subprocess.run(
                ["pwsh", "-NoLogo", "-NoProfile", "-NonInteractive", "-File",
                 str(ROOT / "infra/scripts/ClearAppSettings.ps1"), "-OutputPath", str(path)],
                text=True, capture_output=True, check=True)
            self.assertEqual(path.read_text(), original)
            self.assertFalse(Path(str(path) + ".backup").exists())

    def generate_with_scope_vault(self, *, target="test", scope=TEST_SCOPE, error="",
                                  caller="", tenant=TEST_TENANT, resource_group=None, runner_settings=None,
                                  oauth_profile=""):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            parameters = root / "main.bicepparam"
            parameters.write_text("using 'main.bicep'\n")
            wrapper = root / "invoke.ps1"
            wrapper.write_text(FAKE_SCOPE_CLI)
            log = root / "azure.txt"
            environment = {name: value for name, value in os.environ.items()
                           if not name.upper().startswith("APPSETTING_")}
            environment.update({"AZURE_ENV_NAME": target,
                                "AZURE_RESOURCE_GROUP": resource_group or f"rg-niobium-agents-{target}",
                                "AZURE_TENANT_ID": tenant,
                                "HOOK_SCRIPT": str(ROOT / "infra/scripts/SetAppSettings.ps1"),
                                "PARAMETER_FILE": str(parameters), "FAKE_AZ_LOG": str(log),
                                "FAKE_AZ_SCOPE": scope, "FAKE_AZ_ERROR": error, "FAKE_AZ_CALLER": caller,
                                "FAKE_AZ_OAUTH_PROFILE": oauth_profile})
            environment.update(runner_settings or {})
            result = subprocess.run(["pwsh", "-NoLogo", "-NoProfile", "-NonInteractive", "-File", str(wrapper)],
                                    env=environment, text=True, capture_output=True)
            return result, parameters.read_text(), log.read_text().splitlines() if log.exists() else []

    def test_approved_test_scope_reprovisions_without_an_existing_app(self):
        result, parameters, calls = self.generate_with_scope_vault()

        self.assertEqual(0, result.returncode, result.stderr)
        self.assertIn(f"param testOAuthDiscoveryScope = '{TEST_SCOPE}'", parameters)
        self.assertNotIn(TEST_SCOPE, result.stdout + result.stderr)
        self.assertEqual(3, len(calls))
        self.assertIn("keyvault secret show --vault-name niobiumagents-kv-test --name oauth-prm-discovery-scope", calls[1])
        self.assertNotIn("GatewayAuthenticationOptions", parameters)

    def test_production_skips_test_scope_and_unconfigured_test_emits_no_scope(self):
        for settings in ({"target": "prod"}, {"scope": "disabled"}, {"error": "SecretNotFound"}):
            with self.subTest(settings=settings):
                result, parameters, calls = self.generate_with_scope_vault(**settings)

                self.assertEqual(0, result.returncode, result.stderr)
                self.assertNotIn("testOAuthDiscoveryScope", parameters)
                if settings.get("target") == "prod":
                    self.assertEqual([], calls)

    def test_failed_vault_read_stops_before_generating_parameters(self):
        result, parameters, _ = self.generate_with_scope_vault(error="Forbidden")

        self.assertNotEqual(0, result.returncode)
        self.assertEqual("using 'main.bicep'\n", parameters)
        self.assertNotIn("synthetic failure", result.stderr)

    def test_test_caller_projects_only_the_expected_settings_and_existing_secret_reference(self):
        result, parameters, calls = self.generate_with_scope_vault(
            scope=TEST_CALLER_SCOPE, caller=json.dumps(TEST_CALLER)
        )

        self.assertEqual(0, result.returncode, result.stderr)
        expected_settings = {
            "GatewayAuthenticationOptions__TenantId": TEST_TENANT,
            "GatewayAuthenticationOptions__Audience": TEST_CALLER["audience"],
            "GatewayAuthenticationOptions__AllowedClientIds__0": TEST_CALLER["allowedClientId"],
            "GatewayAuthenticationOptions__RequiredScope": "AgentGateway.Dispatch",
            "AgentGatewayOptions__InternalWorkspaceKey": TEST_CALLER["workspaceKey"],
            "AgentGatewayCredentialReference__Alias": TEST_CALLER["credentialAlias"],
            "AgentGatewayCredentialReference__Value": (
                "@Microsoft.KeyVault(SecretUri=https://niobiumagents-kv-test.vault.azure.net/secrets/"
                f"AgentGatewayOptions--CredentialAliases--{TEST_CALLER['credentialAlias']}/)"
            ),
        }
        self.assertEqual(len(expected_settings), parameters.count("    name: "))
        for name, value in expected_settings.items():
            self.assertIn(f"name: '{name}'\n    value: '{value}'", parameters)
            self.assertRegex(name, r"^[a-zA-Z0-9_.]+$")
        self.assertIn("keyvault secret show --vault-name niobiumagents-kv-test --name gateway-caller-configuration", calls[2])
        self.assertEqual(4, len(calls))
        self.assertNotIn("useTestVersionedOAuthDiscovery", parameters)
        self.assertNotIn(TEST_CALLER["credentialAlias"], "\n".join(calls))
        self.assertNotIn(TEST_CALLER["allowedClientId"], result.stdout + result.stderr)

    def test_approved_entra_profile_requires_the_test_caller_configuration(self):
        for target, resource_group, caller, enabled in (
                ("test", "rg-niobium-agents-test", json.dumps(TEST_CALLER), True),
                ("test", "rg-niobium-agents-test", "", False),
                ("test", "another-test-group", json.dumps(TEST_CALLER), False),
                ("prod", "rg-niobium-agents-prod", json.dumps(TEST_CALLER), False)):
            with self.subTest(target=target, resource_group=resource_group, enabled=enabled):
                result, parameters, calls = self.generate_with_scope_vault(
                    target=target, resource_group=resource_group, scope=TEST_CALLER_SCOPE,
                    caller=caller, oauth_profile="2026-08")

                self.assertEqual(0, result.returncode, result.stderr)
                self.assertEqual(enabled, "param useTestVersionedOAuthDiscovery = true" in parameters)
                self.assertEqual(enabled, any("--name oauth-prm-entra-profile" in call for call in calls))

    def test_unknown_entra_profile_or_competing_prm_setting_is_rejected(self):
        for profile, settings in (
                ("unexpected-profile", {}),
                ("2026-08", {"APPSETTING_WEBSITE_AUTH_PRM_DEFAULT_WITH_SCOPES": TEST_SCOPE}),
                ("2026-08", {"APPSETTING_TestOAuthDiscovery__UseVersionedEntra": "true"})):
            with self.subTest(profile=profile, settings=settings):
                result, parameters, _ = self.generate_with_scope_vault(
                    scope=TEST_CALLER_SCOPE, caller=json.dumps(TEST_CALLER),
                    oauth_profile=profile, runner_settings=settings)

                self.assertNotEqual(0, result.returncode)
                self.assertEqual("using 'main.bicep'\n", parameters)

    def test_test_caller_does_not_project_to_production_other_groups_or_disabled_configuration(self):
        cases = (
            {"target": "prod", "caller": json.dumps(TEST_CALLER)},
            {"resource_group": "other-test-resource-group", "caller": json.dumps(TEST_CALLER)},
            {"caller": "disabled"},
        )
        for settings in cases:
            with self.subTest(settings=settings):
                result, parameters, calls = self.generate_with_scope_vault(scope=TEST_CALLER_SCOPE, **settings)
                self.assertEqual(0, result.returncode, result.stderr)
                self.assertNotIn("GatewayAuthenticationOptions", parameters)
                self.assertNotIn("AgentGatewayCredentialReference", parameters)
                self.assertNotIn("CredentialAliases", parameters)
                if "target" in settings or "resource_group" in settings:
                    self.assertEqual([], calls)

    def test_invalid_or_conflicting_caller_input_leaves_parameters_unchanged(self):
        caller = json.dumps(TEST_CALLER)
        cases = (
            {"caller": "unparseable-sensitive-placeholder"},
            {"caller": json.dumps(TEST_CALLER | {"credentialAlias": "unsafe'value"})},
            {"caller": caller, "tenant": TEST_CALLER["audience"]},
            {"caller": caller, "scope": TEST_SCOPE},
            {"caller": caller, "scope": "disabled"},
            {"caller": caller, "runner_settings": {"APPSETTING_GatewayAuthenticationOptions__Audience": "other"}},
            {"caller": caller, "runner_settings": {"APPSETTING_GatewayAuthenticationOptions__AllowedClientIds__1": "other"}},
            {"caller": caller, "runner_settings": {"APPSETTING_AgentGatewayCredentialReference__Value": "other"}},
            {"caller": caller, "runner_settings": {"APPSETTING_KV_AgentGatewayOptions__CredentialAliases__other": "other"}},
        )
        for settings in cases:
            with self.subTest(settings=settings):
                result, parameters, _ = self.generate_with_scope_vault(**({"scope": TEST_CALLER_SCOPE} | settings))
                self.assertNotEqual(0, result.returncode)
                self.assertEqual("using 'main.bicep'\n", parameters)
                self.assertNotIn("unparseable-sensitive-placeholder", result.stdout + result.stderr)


if __name__ == "__main__":
    unittest.main()
