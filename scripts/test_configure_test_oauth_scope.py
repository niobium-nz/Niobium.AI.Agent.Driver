from contextlib import redirect_stdout
from email.message import Message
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

    def test_untrusted_metadata_reference_is_never_requested(self):
        client = Mock()
        client.open.side_effect = challenge("https://unapproved.example/discovery")

        self.assertFalse(scope.metadata_matches(client, ORIGIN, DESIRED, ISSUER))
        self.assertEqual(1, client.open.call_count)

    def test_backup_remains_private_and_preserves_absent_value(self):
        snapshot = None

        def azure(operation, *args):
            nonlocal snapshot
            if args[:2] == ("keyvault", "show"):
                self.assertIn(scope.GROUP, args)
                return scope.VAULT + "\n"
            if args[2] == "set":
                file = Path(args[args.index("--file") + 1])
                self.assertEqual(0o600, file.stat().st_mode & 0o777)
                snapshot = file.read_text()
            if args[2] == "show":
                return json.dumps(snapshot)
            return ""

        with patch.object(scope, "azure", side_effect=azure):
            scope.save_rollback(None, BACKUP)

        self.assertEqual({"setting": scope.SETTING, "previous": None}, json.loads(snapshot))

    def test_unverified_backup_stops_before_app_write(self):
        with (patch.object(scope, "verify_protected_test"),
              patch.object(scope, "read_scope_setting", return_value="prior"),
              patch.object(scope, "azure", side_effect=[scope.VAULT, "", json.dumps("wrong backup")]),
              patch.object(scope, "write_scope_setting") as write):
            with self.assertRaisesRegex(scope.ScopeConfigurationError, "rollback value could not be confirmed"):
                self.configure()

        write.assert_not_called()

    def test_unchanged_setting_only_checks_live_discovery(self):
        with (patch.object(scope, "verify_protected_test"),
              patch.object(scope, "read_scope_setting", return_value=DESIRED),
              patch.object(scope, "save_rollback") as backup, patch.object(scope, "write_scope_setting") as write,
              patch.object(scope, "verify_discovery") as discover):
            self.configure()

        backup.assert_not_called()
        write.assert_not_called()
        discover.assert_called_once_with(ORIGIN, DESIRED, ISSUER)

    def test_changed_setting_between_backup_and_write_is_preserved(self):
        with (patch.object(scope, "verify_protected_test"), patch.object(scope, "save_rollback"),
              patch.object(scope, "read_scope_setting", side_effect=["prior", "external"]),
              patch.object(scope, "write_scope_setting") as write):
            with self.assertRaisesRegex(scope.ScopeConfigurationError, "changed before the approved write"):
                self.configure()

        write.assert_not_called()

    def test_failed_discovery_restores_present_empty_and_absent_setting(self):
        for previous in ("prior", "", None):
            with (self.subTest(previous=previous), patch.object(scope, "verify_protected_test") as health,
                  patch.object(scope, "read_scope_setting", side_effect=[previous, previous, DESIRED]),
                  patch.object(scope, "write_scope_setting") as write, patch.object(scope, "save_rollback"),
                  patch.object(scope, "verify_discovery", side_effect=scope.ScopeConfigurationError("discovery"))):
                with self.assertRaisesRegex(scope.ScopeConfigurationError, "prior setting was restored"):
                    self.configure()

            self.assertEqual([call(DESIRED), call(previous)], write.call_args_list)
            self.assertEqual(3, health.call_count)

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


if __name__ == "__main__":
    unittest.main()
