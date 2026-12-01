"""Apply one reviewed TEST App Service discovery setting and preserve its rollback value."""

from http.client import HTTPException
import json
import os
from pathlib import Path
import re
import runpy
import subprocess
import sys
from tempfile import NamedTemporaryFile
import time
from urllib.error import HTTPError
from urllib.parse import urlsplit
from urllib.request import ProxyHandler, Request, build_opener
from uuid import UUID

from probe_gateway_auth import MCP_PATH, NoRedirect


GROUP = "rg-niobium-agents-test"
APP = "niobiumagents-func-test"
VAULT = "niobiumagents-kv-test"
SETTING = "WEBSITE_AUTH_PRM_DEFAULT_WITH_SCOPES"
PROVISIONED_SCOPE = "oauth-prm-discovery-scope"


class ScopeConfigurationError(RuntimeError):
    """Report fixed error categories without Azure response details."""


def azure(operation, *args, timeout=45, missing_secret_ok=False):
    environment = {key: value for key, value in os.environ.items()
                   if key not in {"AZURE_CONFIG_DIR", "READONLY_API_ACCESS_TOKEN"}}
    try:
        result = subprocess.run(["az", *args, "--only-show-errors"], env=environment,
                                capture_output=True, text=True, timeout=timeout)
    except (OSError, subprocess.SubprocessError):
        raise ScopeConfigurationError(f"Azure could not {operation}.") from None
    if result.returncode != 0:
        if missing_secret_ok and re.search(r"(?m)(^ERROR: \(SecretNotFound\)|^Code: SecretNotFound\s*$)", result.stderr):
            return "null"
        raise ScopeConfigurationError(f"Azure could not {operation}.")
    return result.stdout


def read_scope_setting():
    query = f"[?name=='{SETTING}'].value"
    raw = azure("read the TEST discovery setting", "functionapp", "config", "appsettings", "list",
                "--resource-group", GROUP, "--name", APP, "--query", query, "--output", "json")
    try:
        values = json.loads(raw)
    except ValueError:
        raise ScopeConfigurationError("Azure returned an invalid discovery setting report.") from None
    if values == []:
        return None
    if not isinstance(values, list) or len(values) != 1 or not isinstance(values[0], str):
        raise ScopeConfigurationError("Azure returned an ambiguous discovery setting.")
    return values[0]


def verify_vault():
    vault = azure("verify the TEST vault", "keyvault", "show", "--resource-group", GROUP,
                  "--name", VAULT, "--query", "name", "--output", "tsv").strip()
    if vault != VAULT:
        raise ScopeConfigurationError("The TEST rollback vault could not be verified.")


def read_vault_value(name, *, missing_secret_ok=False):
    stored = azure("read the approved TEST vault entry", "keyvault", "secret", "show",
                   "--vault-name", VAULT, "--name", name, "--query", "value", "--output", "json",
                   missing_secret_ok=missing_secret_ok)
    return json.loads(stored)


def write_vault_value(name, value, content_type):
    write_error = None
    with NamedTemporaryFile(mode="w", encoding="utf-8") as file:
        file.write(value)
        file.flush()
        try:
            azure("write the approved TEST vault entry", "keyvault", "secret", "set",
                  "--vault-name", VAULT, "--name", name, "--file", file.name,
                  "--content-type", content_type, "--output", "none")
        except ScopeConfigurationError as error:
            write_error = error
    if read_vault_value(name) != value:
        raise write_error or ScopeConfigurationError("The private TEST vault entry could not be confirmed.")


def write_scope_setting(value):
    args = ["functionapp", "config", "appsettings"]
    target = ["--resource-group", GROUP, "--name", APP, "--output", "none"]
    write_error = None
    try:
        if value is None:
            azure("restore the absent TEST discovery setting", *args, "delete", *target,
                  "--setting-names", SETTING, timeout=150)
        else:
            with NamedTemporaryFile(mode="w", encoding="utf-8") as file:
                json.dump({SETTING: value}, file)
                file.flush()
                azure("write the TEST discovery setting", *args, "set", *target, "--settings", "@" + file.name,
                      timeout=150)
    except ScopeConfigurationError as error:
        write_error = error
    if read_scope_setting() != value:
        raise write_error or ScopeConfigurationError("Azure did not confirm the expected discovery setting.")


def verify_protected_test(origin, expected_commit, bearer):
    verifier = runpy.run_path(str(Path(__file__).with_name("read-only-deployment.py")))
    try:
        passed = verifier["check"](origin, expected_commit, wait_seconds=120, access_token=bearer)
    except (HTTPException, RecursionError):
        raise ScopeConfigurationError("The protected TEST health response was interrupted or invalid.") from None
    if not passed:
        raise ScopeConfigurationError("Protected TEST health did not pass on the exact reviewed deployment.")
    if not verifier["check_test_execution_settings"](os.environ)["passed"]:
        raise ScopeConfigurationError("The TEST execution settings did not match the disabled baseline.")


def metadata_matches(client, origin, expected_scope, expected_issuer):
    expected_path = "/.well-known/oauth-protected-resource" + MCP_PATH
    request = Request(origin + MCP_PATH, headers={"Accept": "text/event-stream"}, method="GET")
    try:
        with client.open(request, timeout=8):
            return False
    except HTTPError as error:
        with error:
            header = error.headers.get("WWW-Authenticate", "")
            reference = re.search(r'\bresource_metadata\s*=\s*"([^"\r\n]+)"', header, re.IGNORECASE)
            if (error.code != 401 or not re.match(r"\s*Bearer\b", header, re.IGNORECASE)
                    or not reference or reference.group(1) != origin + expected_path):
                return False
    with client.open(Request(origin + expected_path, headers={"Accept": "application/json"}), timeout=8) as response:
        raw = response.read(8193)
        if response.getcode() != 200 or len(raw) > 8192:
            return False
    metadata = json.loads(raw)
    if not isinstance(metadata, dict) or metadata.get("resource") != origin + MCP_PATH:
        return False
    scopes = metadata.get("scopes_supported")
    issuers = metadata.get("authorization_servers")
    return scopes == [expected_scope] and isinstance(issuers, list) and expected_issuer in issuers


def verify_discovery(origin, expected_scope, expected_issuer):
    client = build_opener(NoRedirect(), ProxyHandler({}))
    deadline = time.monotonic() + 120
    while time.monotonic() < deadline:
        try:
            if metadata_matches(client, origin, expected_scope, expected_issuer):
                return
        except (OSError, HTTPException, ValueError, RecursionError):
            pass
        time.sleep(4)
    raise ScopeConfigurationError("The TEST OAuth challenge or advertised scope did not match the approved resource.")


def persist_scope(previous, desired):
    current = read_vault_value(PROVISIONED_SCOPE, missing_secret_ok=True)
    if current == desired:
        return
    if current != previous:
        raise ScopeConfigurationError("The TEST provisioning scope changed during verification.")
    write_vault_value(PROVISIONED_SCOPE, desired, "text/plain")


def update_scope(origin, expected_commit, bearer, previous, desired, issuer, backup_name, previous_provisioning):
    snapshot = json.dumps({"setting": SETTING, "previous": previous})
    write_vault_value(backup_name, snapshot, "application/json")
    print(f"TEST Key Vault rollback reference {backup_name}", flush=True)
    if read_scope_setting() != previous:
        raise ScopeConfigurationError("The TEST discovery setting changed before the approved write.")
    discovery_verified = False
    try:
        write_scope_setting(desired)
        verify_protected_test(origin, expected_commit, bearer)
        verify_discovery(origin, desired, issuer)
        discovery_verified = True
        persist_scope(previous_provisioning, desired)
    except (ScopeConfigurationError, KeyError, ValueError, OSError):
        try:
            current = read_scope_setting()
            if discovery_verified:
                provisioned = read_vault_value(PROVISIONED_SCOPE, missing_secret_ok=True)
                if provisioned == desired and current == desired:
                    return
                if provisioned != previous_provisioning:
                    raise ScopeConfigurationError("The TEST provisioning scope changed during rollback.")
            if current == desired:
                write_scope_setting(previous)
            elif current != previous:
                raise ScopeConfigurationError("The TEST discovery setting changed during rollback.")
            verify_protected_test(origin, expected_commit, bearer)
        except (ScopeConfigurationError, KeyError, ValueError, OSError):
            raise ScopeConfigurationError(f"TEST scope or provisioning failed. Review rollback reference {backup_name}.") from None
        raise ScopeConfigurationError("TEST scope or provisioning failed and the prior setting was restored.") from None


def configure_scope(origin, expected_commit, bearer, desired, issuer, backup_name):
    verify_protected_test(origin, expected_commit, bearer)
    verify_vault()
    before_provisioning = read_vault_value(PROVISIONED_SCOPE, missing_secret_ok=True)
    if before_provisioning not in (None, "disabled", desired):
        raise ScopeConfigurationError("An existing TEST provisioning scope requires operator reconciliation.")
    previous = read_scope_setting()
    if previous == desired:
        verify_discovery(origin, desired, issuer)
        persist_scope(before_provisioning, desired)
    else:
        update_scope(origin, expected_commit, bearer, previous, desired, issuer, backup_name, before_provisioning)
    print(f"TEST discovery scope, protected health and disabled execution settings verified on {expected_commit}.")
    print("Verified TEST scope recorded for subsequent Bicep provisioning.")


def main():
    context = {"GITHUB_ACTIONS": "true", "GITHUB_EVENT_NAME": "push", "GITHUB_REF": "refs/heads/main",
               "GITHUB_REPOSITORY": "niobium-nz/Niobium.AI.Agent.Driver", "AZURE_ENV_NAME": "test",
               "AZURE_RESOURCE_GROUP": GROUP, "TEST_HEALTH_AUTH_MODE": "required"}
    if any(os.environ.get(key) != value for key, value in context.items()):
        raise ScopeConfigurationError("The discovery update requires the reviewed Driver TEST workflow.")
    origin = os.environ["READONLY_API_URL"]
    expected_commit = os.environ["READONLY_EXPECTED_COMMIT"]
    if (not re.fullmatch(r"https://niobiumagents-func-test(?:-[a-z0-9]+)?(?:\.[a-z0-9-]+)*\.azurewebsites\.net", origin)
            or not re.fullmatch(r"[0-9a-f]{40}", expected_commit)):
        raise ScopeConfigurationError("The TEST origin or exact deployed commit is invalid.")
    resource_uri = os.environ["TEST_HEALTH_RESOURCE_URI"].rstrip("/")
    resource = urlsplit(resource_uri)
    if (not resource.hostname
            or not re.fullmatch(r"(?:api|https)://[A-Za-z0-9][A-Za-z0-9._~:/%+-]{0,2047}", resource_uri)):
        raise ScopeConfigurationError("The approved TEST resource URI is invalid.")
    issuer = f"https://login.microsoftonline.com/{UUID(os.environ['TEST_HEALTH_TENANT_ID'])}/v2.0"
    run_id, attempt = os.environ["GITHUB_RUN_ID"], os.environ["GITHUB_RUN_ATTEMPT"]
    if not re.fullmatch(r"[0-9]+-[0-9]+", f"{run_id}-{attempt}"):
        raise ScopeConfigurationError("The TEST workflow rollback reference is invalid.")
    configure_scope(origin, expected_commit, os.environ["READONLY_API_ACCESS_TOKEN"],
                    resource_uri + "/AgentGateway.Dispatch", issuer, f"oauth-prm-rollback-{run_id}-{attempt}")


if __name__ == "__main__":
    try:
        main()
    except ScopeConfigurationError as error:
        sys.exit(str(error))
    except (KeyError, ValueError, OSError):
        sys.exit("The reviewed TEST configuration could not be verified.")
