import io
import json
from email.message import Message
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import Mock, patch
from urllib.error import HTTPError

from test_delivery_tools import load

health = load("health", "read-only-deployment.py")
resources = load("resources", "test-resources.py")


class DeployedHealthTests(unittest.TestCase):
    def test_requires_a_ready_json_response_from_the_expected_commit(self):
        expected = "a" * 40
        for payload, mime, success in [
            ({"status": "ready", "commit": expected}, "application/json", True),
            ({"status": "ready", "commit": "b" * 40}, "application/json", False),
            ({"status": "starting", "commit": expected}, "application/json", False),
            ({"status": "ready", "commit": expected}, "text/html", False),
            ([], "application/json", False),
        ]:
            with self.subTest(payload=payload, mime=mime):
                response = io.BytesIO(json.dumps(payload).encode())
                response.status = 200
                response.headers = Message()
                response.headers["Content-Type"] = mime
                opener = Mock()
                opener.open.return_value = response
                self.assertEqual(health.check("https://driver.example.invalid/", expected, 0, opener), success)
                request = opener.open.call_args.args[0]
                self.assertEqual((request.get_method(), request.full_url), ("GET", "https://driver.example.invalid/health"))
                self.assertFalse(request.has_header("Authorization"))

    def test_authenticated_mode_requires_exact_commit_and_denial_of_anonymous_get(self):
        expected = "a" * 40
        origin = "https://driver.example.invalid/"
        for public in (False, True):
            with self.subTest(public=public):
                response = io.BytesIO(json.dumps({"status": "ready", "commit": expected}).encode())
                response.status = 200
                response.headers = Message()
                response.headers["Content-Type"] = "application/json"
                anonymous = io.BytesIO()
                anonymous.status = 200
                denial = HTTPError(origin + "health", 401, "Unauthorized", {}, io.BytesIO())
                opener = Mock()
                opener.open.side_effect = [response, anonymous if public else denial]
                self.assertEqual(not public, health.check(origin, expected, 0, opener, access_token="synthetic-health"))
                authorized, anonymous = [call.args[0] for call in opener.open.call_args_list]
                self.assertEqual((authorized.full_url, authorized.get_method()), (anonymous.full_url, "GET"))
                self.assertEqual("GET", anonymous.get_method())
                self.assertEqual("Bearer synthetic-health", authorized.get_header("Authorization"))
                self.assertFalse(anonymous.has_header("Authorization"))

    def test_authenticated_cli_fails_closed_when_the_credential_is_missing(self):
        expected = "a" * 40
        with TemporaryDirectory() as directory:
            report = Path(directory) / "health.json"
            with patch.dict("os.environ", {"READONLY_EXPECTED_COMMIT": expected,
                                            "READONLY_API_URL": "https://driver.example.invalid"}, clear=True):
                with patch("sys.argv", ["health", "--report", str(report), "--require-authentication"]):
                    with patch.object(health, "build_opener") as opener:
                        with self.assertRaisesRegex(ValueError, "environment-supplied health bearer"):
                            health.main()
                        opener.assert_not_called()
            data = json.loads(report.read_text())
            self.assertEqual("authenticated", data["mode"])
            self.assertEqual(expected, data["commit"])
            self.assertFalse(data["success"])

    def test_invalid_deployment_inputs_fail_before_requests_and_redirects_are_disabled(self):
        opener = Mock()
        for url, sha in [
            ("http://service.invalid", "a" * 40), ("https://service.invalid/action", "a" * 40),
            ("https://service.invalid/?query=x", "a" * 40), ("https://service.invalid", "main"),
            ("https://user@service.invalid", "a" * 40),
        ]:
            with self.subTest(url=url, sha=sha), self.assertRaises(ValueError):
                health.check(url, sha, 0, opener)
        opener.open.assert_not_called()
        self.assertIsNone(health.NoRedirect().redirect_request(None, None, 302, None, None, "https://other.invalid"))

    def test_test_execution_settings_readback_uses_the_deployment_login_and_only_known_states(self):
        environment = {"AZURE_RESOURCE_GROUP": health.TEST_RESOURCE_GROUP, "PATH": "synthetic",
                       "AZURE_CONFIG_DIR": "health-only-login", "READONLY_API_ACCESS_TOKEN": "synthetic-health"}
        rows = [{"name": name, "state": state} for name, state in health.TEST_EXECUTION_DEFAULTS.items()]
        rows.append({"name": "unrelated", "state": "synthetic-private"})
        with patch.object(health.subprocess, "check_output", return_value=json.dumps(rows)) as azure:
            result = health.check_test_execution_settings(environment)
        self.assertTrue(result["passed"])
        self.assertEqual(health.TEST_EXECUTION_DEFAULTS, result["observed"])
        args = azure.call_args.args[0]
        self.assertEqual(args[:4], ["az", "functionapp", "config", "appsettings"])
        self.assertEqual(args[args.index("--resource-group") + 1], health.TEST_RESOURCE_GROUP)
        self.assertEqual(args[args.index("--name") + 1], "niobiumagents-func-test")
        self.assertEqual(azure.call_args.kwargs["env"],
                         {"AZURE_RESOURCE_GROUP": health.TEST_RESOURCE_GROUP, "PATH": "synthetic"})
        self.assertEqual(health.subprocess.DEVNULL, azure.call_args.kwargs["stderr"])

    def test_test_execution_settings_readback_rejects_unexpected_missing_and_duplicate_flags(self):
        environment = {"AZURE_RESOURCE_GROUP": health.TEST_RESOURCE_GROUP}
        default_rows = [{"name": name, "state": state} for name, state in health.TEST_EXECUTION_DEFAULTS.items()]
        expected_name = default_rows[0]["name"]
        for rows, state in [([{"name": expected_name, "state": "true"}, *default_rows[1:]], "true"),
                            (default_rows[1:], "missing"), (default_rows + default_rows[:1], "duplicate"),
                            ([{"name": expected_name, "state": "synthetic-private"}, *default_rows[1:]], "invalid")]:
            with self.subTest(state=state), patch.object(health.subprocess, "check_output", return_value=json.dumps(rows)):
                result = health.check_test_execution_settings(environment)
                self.assertFalse(result["passed"])
                self.assertEqual(state, result["observed"][expected_name])
        with patch.object(health.subprocess, "check_output") as azure:
            result = health.check_test_execution_settings({"AZURE_RESOURCE_GROUP": "rg-niobium-agents-prod"})
            self.assertFalse(result["passed"])
            azure.assert_not_called()

    def test_workflow_requires_settings_readback_after_ready_test_health_only(self):
        for event, stage, ready, flag_passed, read_flags, success in [
            ("push", "test", True, True, True, True),
            ("push", "test", True, False, True, False),
            ("push", "test", False, True, False, False),
            ("pull_request", "prod", True, False, False, True),
        ]:
            with self.subTest(event=event, stage=stage, ready=ready, flag_passed=flag_passed), TemporaryDirectory() as directory:
                report = Path(directory) / "health.json"
                environment = {"GITHUB_ACTIONS": "true", "GITHUB_EVENT_NAME": event, "AZURE_ENV_NAME": stage,
                               "READONLY_API_URL": "https://driver.example.invalid", "READONLY_EXPECTED_COMMIT": "a" * 40}
                flags = {"check": "test_execution_settings", "passed": flag_passed}
                with (patch.dict("os.environ", environment, clear=True),
                      patch("sys.argv", ["health", "--report", str(report)]),
                      patch.object(health, "check", return_value=ready),
                      patch.object(health, "check_test_execution_settings", return_value=flags) as check_flags,
                      patch("sys.stdout", new_callable=io.StringIO)):
                    self.assertEqual(0 if success else 1, health.main())
                result = json.loads(report.read_text())
                self.assertEqual(read_flags, check_flags.called)
                self.assertEqual(2 if read_flags else 1, len(result["checks"]))
                self.assertEqual(success, result["success"])
                self.assertEqual("deployed_health_and_settings", result["evidence"])
                self.assertEqual("NOT RUN", result["deployed_mcp_ingress"])
                self.assertEqual("NOT RUN", result["live_provider_execution"])

    def test_origin_is_read_from_the_named_function_in_each_environment(self):
        for environment in ("test", "prod"):
            function = f"driver-func-{environment}"
            hostname = f"{function}-abcd.region.azurewebsites.net"
            with patch.object(resources.subprocess, "check_output", return_value=hostname) as azure:
                origin = resources.resolve_origin(environment, "driver", "driver-group")
                args = azure.call_args.args[0]
                self.assertEqual(args[:3], ["az", "resource", "show"])
                self.assertEqual(args[args.index("--resource-group") + 1], "driver-group")
                self.assertEqual(args[args.index("--name") + 1], function)
                self.assertEqual(origin, "https://" + hostname)

    def test_unexpected_default_host_fails(self):
        with patch.object(resources.subprocess, "check_output", return_value="other.azurewebsites.net"):
            with self.assertRaises(ValueError):
                resources.resolve_origin("test", "driver", "driver-group")
