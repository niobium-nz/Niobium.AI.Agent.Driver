using System.Diagnostics;
using System.Text.Json;

namespace Niobium.AI.Agent.Driver.Deployment.Tests;

[TestClass]
public sealed class TestExecutionSettingsTests
{
    private const string ResourceGroup = "rg-niobium-agents-test";
    private const string FunctionApp = "niobiumagents-func-test";
    private static readonly (string Name, bool Expected)[] ExecutionSettings =
    [
        ("AgentGatewayOptions__Enabled", false),
        ("AgentGatewayOptions__EnableTrackedJobs", false),
        ("AgentGatewayOptions__EnableTrackedJobAccess", false),
        ("AgentGatewayOptions__EnableJobMaintenance", false),
        ("AgentGatewayOptions__EnableProviderRunPolling", false),
        ("AgentGatewayOptions__EnableParentContinuation", false),
        ("AzureWebJobs.MaintainAgentJobs.Disabled", true)
    ];

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task TestDeploymentUsesDisabledExecutionSettings()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
        {
            Assert.Inconclusive("This test uses the authenticated GitHub TEST deployment.");
        }

        Assert.IsTrue(Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME") == "push" &&
            Environment.GetEnvironmentVariable("AZURE_ENV_NAME") == "test" &&
            Environment.GetEnvironmentVariable("AZURE_RESOURCE_GROUP") == ResourceGroup,
            "Settings readback requires the Driver TEST deployment context.");

        string names = string.Join(", ", ExecutionSettings.Select(setting => $"'{setting.Name}'"));
        string query = $"[?contains([{names}], name)].{{name: name, enabled: value == 'true', disabled: value == 'false'}}";
        ProcessStartInfo start = new("az")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string argument in new[]
        {
            "functionapp", "config", "appsettings", "list", "--resource-group", ResourceGroup,
            "--name", FunctionApp, "--query", query, "--output", "json", "--only-show-errors"
        })
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start) ?? throw new InvalidOperationException("Could not start Azure CLI.");
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        // Retain only the projected flags. CLI diagnostics can contain other environment data.
        Task diagnostics = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        using CancellationTokenSource timeout = new(TimeSpan.FromMinutes(1));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            if (!process.HasExited) { process.Kill(entireProcessTree: true); }
            throw new InvalidOperationException("The Azure TEST settings readback timed out.");
        }

        await diagnostics;
        Assert.AreEqual(0, process.ExitCode, "Azure CLI could not read the TEST execution settings.");
        using JsonDocument settings = JsonDocument.Parse(await output);
        List<string> mismatches = [];
        foreach ((string name, bool expected) in ExecutionSettings)
        {
            JsonElement[] rows = settings.RootElement.EnumerateArray()
                .Where(row => row.GetProperty("name").GetString() == name).ToArray();
            string observed = "missing";
            if (rows.Length == 1)
            {
                JsonElement row = rows[0];
                bool enabled = row.GetProperty("enabled").GetBoolean();
                bool disabled = row.GetProperty("disabled").GetBoolean();
                observed = (enabled, disabled) switch
                {
                    (true, false) => "true",
                    (false, true) => "false",
                    _ => "invalid"
                };
            }
            else if (rows.Length > 1)
            {
                observed = "duplicate";
            }

            TestContext.WriteLine($"{name}={observed}");
            if (observed != (expected ? "true" : "false")) { mismatches.Add(name); }
        }

        Assert.IsEmpty(mismatches, $"Unexpected TEST execution settings: {string.Join(", ", mismatches)}.");
    }
}
