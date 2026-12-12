using System.Text.Json;
using System.Text.RegularExpressions;

namespace Niobium.AI.Agent.Driver.Deployment.Tests;

[TestClass]
public sealed class DeployedHealthEvidenceTests
{
    [TestMethod]
    public void TestDeploymentRecordedExactCommitHealthAndDefaultOffSettings()
    {
        string? root = Environment.GetEnvironmentVariable("GITHUB_WORKSPACE");
        string? commit = Environment.GetEnvironmentVariable("GITHUB_SHA");
        Assert.IsNotNull(root, "GITHUB_WORKSPACE must identify the runner workspace containing the TEST health report.");
        Assert.IsNotNull(commit, "GITHUB_SHA must identify the expected TEST deployment.");
        Assert.IsTrue(Regex.IsMatch(commit, "\\A[0-9a-f]{40}\\z"), "An exact TEST deployment SHA is required.");

        string path = Path.Combine(root, "artifacts", "deployed", "health.json");
        Assert.IsTrue(File.Exists(path), "The deployed health and settings report is required.");
        using JsonDocument report = JsonDocument.Parse(File.ReadAllBytes(path));
        JsonElement evidence = report.RootElement;
        Assert.AreEqual("deployed_health_and_settings", evidence.GetProperty("evidence").GetString());
        Assert.AreEqual(commit, evidence.GetProperty("commit").GetString());
        Assert.IsTrue(evidence.GetProperty("success").GetBoolean());
        Assert.AreEqual("NOT RUN", evidence.GetProperty("deployed_mcp_ingress").GetString());
        Assert.AreEqual("NOT RUN", evidence.GetProperty("live_provider_execution").GetString());

        JsonElement checks = evidence.GetProperty("checks");
        Assert.AreEqual(2, checks.GetArrayLength());
        string?[] passedChecks = checks.EnumerateArray()
            .Where(check => check.GetProperty("passed").GetBoolean())
            .Select(check => check.GetProperty("check").GetString())
            .ToArray();
        CollectionAssert.AreEquivalent(new[] { "deployed_commit", "test_execution_settings" }, passedChecks);
    }
}
