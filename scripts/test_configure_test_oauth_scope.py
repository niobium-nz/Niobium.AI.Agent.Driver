from contextlib import redirect_stdout
from email.message import Message
from http.client import IncompleteRead
from io import BytesIO, StringIO
import json
import os
from pathlib import Path
import unittest
from unittest.mock import Mock, call, patch
from urllib.error import HTTPError

import configure_test_oauth_scope as scope


ORIGIN = "https://niobiumagents-func-test.azurewebsites.net"
COMMIT = "a" * 40
DESIRED = "api://test-resource/AgentGateway.Dispatch"
ISSUER = "https://login.microsoftonline.com/00000000-0000-0000-0000-000000000001/v2.0"
BACKUP = "oauth-prm-rollback-123-1"
MCP = ORIGIN + scope.MCP_PATH
METADATA = ORIGIN + "/.well-known/oauth-protected-resource" + scope.MCP_PATH


def challenge(reference):
    headers = Message()
    headers["WWW-Authenticate"] = f'Bearer resource_metadata="{reference}"'
    return HTTPError(MCP, 401, "Denied", headers, BytesIO())


class TestDiscoveryScope(unittest.TestCase):
    def test_successful_discovery_reads_only_anonymous_gets_on_the_test_origin(self):
        metadata = {"resource": MCP, "scopes_supported": [DESIRED], "authorization_servers": [ISSUER]}
        with patch.object(scope, "Request", wraps=scope.Request) as request:
            client = Mock()
            response = client.open.return_value
            response.__enter__ = Mock(return_value=response)
            response.__exit__ = Mock(return_value=False)
            response.read.return_value = json.dumps(metadata).encode()
            response.getcode.return_value = 200
            client.open.side_effect = [challenge(METADATA), response]

            self.assertTrue(scope.metadata_matches(client, ORIGIN, DESIRED, ISSUER))

        self.assertEqual([MCP, METADATA], [invocation.args[0] for invocation in request.call_args_list])
        self.assertTrue(all(item.args[0].get_method() == "GET" and not item.args[0].has_header("Authorization")
                            for item in client.open.call_args_list))

    def test_metadata_with_extra_scope_does_not_pass(self):
        client = Mock()
        response = client.open.return_value
        response.__enter__ = Mock(return_value=response)
        response.__exit__ = Mock(return_value=False)
        response.read.return_value = json.dumps({"resource": MCP, "authorization_servers": [ISSUER],
                                                  "scopes_supported": [DESIRED, "unapproved"]}).encode()
        response.getcode.return_value = 200
        client.open.side_effect = [challenge(METADATA), response]

        self.assertFalse(scope.metadata_matches(client, ORIGIN, DESIRED, ISSUER))

    def test_untrusted_metadata_reference_is_never_requested(self):
        client = Mock()
        client.open.side_effect = challenge("https://unapproved.example/discovery")

        self.assertFalse(scope.metadata_matches(client, ORIGIN, DESIRED, ISSUER))
        self.assertEqual(1, client.open.call_count)

    def test_backup_remains_private_and_preserves_absent_value(self):
        snapshot = None

        def azure(operation, *args, **kwargs):
            nonlocal snapshot
            if args[2] == "set":
                file = Path(args[args.index("--file") + 1])
                if os.name != "nt":
                    self.assertEqual(0o600, file.stat().st_mode & 0o777)
                snapshot = file.read_text()
            if args[2] == "show":
                return json.dumps(snapshot)
            return ""

        with patch.object(scope, "azure", side_effect=azure):
            scope.write_vault_value(BACKUP, json.dumps({"setting": scope.SETTING, "previous": None}), "application/json")

        self.assertEqual({"setting": scope.SETTING, "previous": None}, json.loads(snapshot))

    def test_unverified_backup_stops_before_app_write(self):
        with (patch.object(scope, "verify_protected_test"),
              patch.object(scope, "read_scope_setting", return_value="prior"),
              patch.object(scope, "azure", side_effect=[scope.VAULT, "null", "", json.dumps("wrong backup")]),
              patch.object(scope, "write_scope_setting") as write):
            with self.assertRaisesRegex(scope.ScopeConfigurationError, "vault entry could not be confirmed"):
                self.configure()

        write.assert_not_called()

    def test_unchanged_setting_records_provisioning_only_after_live_verification(self):
        order = Mock()
        with (patch.object(scope, "verify_protected_test"),
              patch.object(scope, "verify_vault"), patch.object(scope, "read_vault_value", return_value=None),
              patch.object(scope, "read_scope_setting", return_value=DESIRED),
              patch.object(scope, "write_scope_setting") as write,
              patch.object(scope, "write_vault_value", order.persist), patch.object(scope, "verify_discovery", order.discover)):
            self.configure()

        write.assert_not_called()
        self.assertEqual([call.discover(ORIGIN, DESIRED, ISSUER),
                          call.persist(scope.PROVISIONED_SCOPE, DESIRED, "text/plain")], order.mock_calls)

    def test_changed_setting_between_backup_and_write_is_preserved(self):
        with (patch.object(scope, "write_vault_value"),
              patch.object(scope, "read_scope_setting", return_value="external"),
              patch.object(scope, "write_scope_setting") as write):
            with self.assertRaisesRegex(scope.ScopeConfigurationError, "changed before the approved write"):
                self.update("prior")

        write.assert_not_called()

    def test_failed_discovery_restores_present_empty_and_absent_setting(self):
        for previous in ("prior", "", None):
            with (self.subTest(previous=previous), patch.object(scope, "verify_protected_test") as health,
                  patch.object(scope, "read_scope_setting", side_effect=[previous, DESIRED]),
                  patch.object(scope, "write_scope_setting") as write, patch.object(scope, "write_vault_value"),
                  patch.object(scope, "verify_discovery", side_effect=scope.ScopeConfigurationError("discovery"))):
                with self.assertRaisesRegex(scope.ScopeConfigurationError, "prior setting was restored"):
                    self.update(previous)

            self.assertEqual([call(DESIRED), call(previous)], write.call_args_list)
            self.assertEqual(2, health.call_count)

    def test_interrupted_post_write_health_response_triggers_rollback(self):
        verifier = {"check": Mock(side_effect=[IncompleteRead(b""), True]),
                    "check_test_execution_settings": Mock(return_value={"passed": True})}
        with (patch.object(scope.runpy, "run_path", return_value=verifier),
              patch.object(scope, "read_scope_setting", side_effect=[None, DESIRED]),
              patch.object(scope, "write_vault_value"), patch.object(scope, "write_scope_setting") as write):
            with self.assertRaisesRegex(scope.ScopeConfigurationError, "prior setting was restored"):
                self.update(None)

        self.assertEqual([call(DESIRED), call(None)], write.call_args_list)

    def test_failed_provisioning_write_restores_prior_setting(self):
        with (patch.object(scope, "verify_protected_test") as health, patch.object(scope, "verify_discovery"),
              patch.object(scope, "read_scope_setting", side_effect=["prior", DESIRED]),
              patch.object(scope, "read_vault_value", return_value=None),
              patch.object(scope, "write_vault_value", side_effect=[None, scope.ScopeConfigurationError("vault")]),
              patch.object(scope, "write_scope_setting") as write):
            with self.assertRaisesRegex(scope.ScopeConfigurationError, "provisioning failed and the prior setting was restored"):
                self.update("prior")

        self.assertEqual([call(DESIRED), call("prior")], write.call_args_list)
        self.assertEqual(2, health.call_count)

    def test_reconciliation_accepts_an_already_committed_provisioning_write(self):
        with (patch.object(scope, "verify_protected_test"), patch.object(scope, "verify_discovery"),
              patch.object(scope, "read_scope_setting", side_effect=["prior", DESIRED]),
              patch.object(scope, "read_vault_value", side_effect=[None, DESIRED]),
              patch.object(scope, "write_vault_value", side_effect=[None, scope.ScopeConfigurationError("vault")]),
              patch.object(scope, "write_scope_setting") as write):
            self.update("prior")

        write.assert_called_once_with(DESIRED)

    def test_write_reports_success_if_azure_committed_before_error(self):
        with (patch.object(scope, "azure", side_effect=scope.ScopeConfigurationError("update reporting failed")),
              patch.object(scope, "read_scope_setting", return_value=DESIRED)):
            scope.write_scope_setting(DESIRED)

    def test_production_job_cannot_apply_test_configuration(self):
        context = {"GITHUB_ACTIONS": "true", "GITHUB_EVENT_NAME": "push", "GITHUB_REF": "refs/heads/main",
                   "GITHUB_REPOSITORY": "niobium-nz/Niobium.AI.Agent.Driver", "AZURE_ENV_NAME": "prod",
                   "AZURE_RESOURCE_GROUP": "rg-niobium-agents-prod", "TEST_HEALTH_AUTH_MODE": "required"}
        with patch.dict(os.environ, context, clear=True), patch.object(scope, "configure_scope") as configure:
            with self.assertRaisesRegex(scope.ScopeConfigurationError, "reviewed Driver TEST workflow"):
                scope.main()

        configure.assert_not_called()

    @staticmethod
    def configure():
        with redirect_stdout(StringIO()):
            scope.configure_scope(ORIGIN, COMMIT, "health-bearer", DESIRED, ISSUER, BACKUP)

    @staticmethod
    def update(previous):
        with redirect_stdout(StringIO()):
            scope.update_scope(ORIGIN, COMMIT, "health-bearer", previous, DESIRED, ISSUER, BACKUP, None)


if __name__ == "__main__":
    unittest.main()
