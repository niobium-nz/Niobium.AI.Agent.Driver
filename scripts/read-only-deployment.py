"""Verify deployed health and the ordinary GitHub TEST execution settings."""
import argparse
from datetime import datetime, timezone
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import time
from urllib.error import HTTPError, URLError
from urllib.parse import urlsplit
from urllib.request import HTTPRedirectHandler, ProxyHandler, Request, build_opener


TEST_RESOURCE_GROUP = "rg-niobium-agents-test"
TEST_EXECUTION_DEFAULTS = {
    "AgentGatewayOptions__Enabled": "false",
    "AgentGatewayOptions__EnableTrackedJobs": "false",
    "AgentGatewayOptions__EnableTrackedJobAccess": "false",
    "AgentGatewayOptions__EnableJobMaintenance": "false",
    "AgentGatewayOptions__EnableProviderRunPolling": "false",
    "AgentGatewayOptions__EnableParentContinuation": "false",
    "AzureWebJobs.MaintainAgentJobs.Disabled": "true",
}


class NoRedirect(HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


def denies_anonymous(client, request):
    try:
        with client.open(request, timeout=10) as response:
            return response.status in (401, 403)
    except HTTPError as error:
        with error:
            return error.code in (401, 403)


def check(origin, expected, wait_seconds=180, opener=None, *, access_token=None):
    parsed = urlsplit(origin)
    if (parsed.scheme != "https" or not parsed.hostname or parsed.username is not None
            or parsed.password is not None or parsed.query or parsed.fragment or parsed.path not in ("", "/")):
        raise ValueError("An HTTPS service origin is required")
    if not re.fullmatch(r"[0-9a-f]{40}", expected):
        raise ValueError("An exact deployment commit is required")
    if access_token is not None and not re.fullmatch(r"[!-~]{1,16384}", access_token):
        raise ValueError("A valid environment-supplied health bearer is required")
    handlers = [NoRedirect()]
    if access_token is not None:
        handlers.append(ProxyHandler({}))
    client = opener or build_opener(*handlers)
    url = origin.rstrip("/") + "/health"
    anonymous = Request(url, method="GET")
    request = anonymous if access_token is None else Request(
        url, method="GET", headers={"Authorization": "Bearer " + access_token})
    deadline = time.monotonic() + wait_seconds
    while True:
        try:
            with client.open(request, timeout=10) as response:
                body = json.loads(response.read(4096))
                ready = (response.status == 200 and response.headers.get_content_type() == "application/json"
                         and isinstance(body, dict) and body.get("status") == "ready" and body.get("commit") == expected)
            if ready and (access_token is None or denies_anonymous(client, anonymous)):
                return True
        except HTTPError as error:
            error.close()
        except (URLError, OSError, ValueError):
            pass
        if time.monotonic() >= deadline:
            return False
        time.sleep(2)


def check_test_execution_settings(environment):
    result = {"check": "test_execution_settings", "passed": False}
    if environment.get("AZURE_RESOURCE_GROUP") != TEST_RESOURCE_GROUP:
        return {**result, "reason": "unexpected_test_resource_group"}

    names = ", ".join(f"'{name}'" for name in TEST_EXECUTION_DEFAULTS)
    query = (f"[?contains([{names}], name)].{{name: name, state: "
             "(value == 'true' && 'true') || (value == 'false' && 'false') || 'invalid'}")
    # Use the runner's existing deployment login for ARM. Keep the health credential separate.
    arm_environment = {name: value for name, value in environment.items()
                       if name not in {"AZURE_CONFIG_DIR", "READONLY_API_ACCESS_TOKEN"}}
    try:
        settings = json.loads(subprocess.check_output(
            ["az", "functionapp", "config", "appsettings", "list", "--resource-group", TEST_RESOURCE_GROUP,
             "--name", "niobiumagents-func-test", "--query", query, "--output", "json", "--only-show-errors"],
            env=arm_environment, text=True, stderr=subprocess.DEVNULL, timeout=60))
    except (OSError, ValueError, subprocess.SubprocessError):
        return {**result, "reason": "settings_read_failed"}
    if not isinstance(settings, list) or any(not isinstance(row, dict) for row in settings):
        return {**result, "reason": "invalid_settings_report"}

    observed = dict.fromkeys(TEST_EXECUTION_DEFAULTS, "missing")
    for row in settings:
        name, state = row.get("name"), row.get("state")
        if not isinstance(name, str) or name not in observed:
            continue
        if observed[name] != "missing":
            observed[name] = "duplicate"
        else:
            observed[name] = state if state in ("true", "false") else "invalid"
    return {**result, "passed": observed == TEST_EXECUTION_DEFAULTS, "observed": observed}


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--report", type=Path, required=True)
    parser.add_argument("--require-authentication", action="store_true",
                        help="Require a health-only bearer from READONLY_API_ACCESS_TOKEN and deny anonymous health.")
    args = parser.parse_args()
    expected = os.environ.get("READONLY_EXPECTED_COMMIT", "")
    commit_check = {"check": "deployed_commit", "passed": False}
    report = {"evidence": "deployed_health_and_settings", "commit": expected, "checks": [commit_check], "success": False,
              "checked_at_utc": datetime.now(timezone.utc).isoformat(), "deployed_mcp_ingress": "NOT RUN",
              "live_provider_execution": "NOT RUN"}
    if args.require_authentication:
        report["mode"] = "authenticated"
    try:
        access_token = os.environ.get("READONLY_API_ACCESS_TOKEN", "") if args.require_authentication else None
        commit_check["passed"] = check(os.environ["READONLY_API_URL"], expected, access_token=access_token)
        if (commit_check["passed"] and os.environ.get("GITHUB_ACTIONS") == "true"
                and os.environ.get("GITHUB_EVENT_NAME") == "push" and os.environ.get("AZURE_ENV_NAME") == "test"):
            settings_check = check_test_execution_settings(os.environ)
            report["checks"].append(settings_check)
            print("TEST execution settings " + json.dumps(settings_check, sort_keys=True))
        report["success"] = all(entry["passed"] for entry in report["checks"])
    finally:
        args.report.parent.mkdir(parents=True, exist_ok=True)
        args.report.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    return 0 if report["success"] else 1


if __name__ == "__main__":
    sys.exit(main())
