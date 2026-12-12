using Azure;
using Azure.Data.Tables;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Niobium.AI.Agent.Driver.Contracts;
using Niobium.AI.Agent.Driver.Core;
using Niobium.AI.Agent.Driver.Core.Dispatch;
using Niobium.AI.Agent.Driver.Core.Domains;
using Niobium.AI.Agent.Driver.Core.Entities;
using Niobium.AI.Agent.Driver.Core.Flows;
using Niobium.AI.Agent.Driver.Core.Jobs;
using Niobium.AI.Agent.Driver.Server.Integration;
using Niobium.AI.Agent.Driver.Server.Security;
using Niobium.AI.Agent.Driver.Server.Tools;
using Niobium.Database.StorageTable;
using System.Text.Json;

namespace Niobium.AI.Agent.Driver.Integration.Tests;

[TestClass]
public sealed class AzuriteAgentJobTests
{
    [TestMethod]
    public async Task RealAdapterEnforcesClaimsPreservesRacingResultsAndPhysicallyPurgesPayloads()
    {
        // Fixed test-only emulator. No environment input may redirect these mutations to Azure.
        TableServiceClient service = new("UseDevelopmentStorage=true");
        string table = "GatewayJob" + Guid.NewGuid().ToString("N");
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(90)); CancellationToken token = deadline.Token;
        await service.CreateTableAsync(table, token);
        try
        {
            LocalFactory factory = new(service);
            CloudTableRepository<AgentJob> repository = new(factory, NullLogger<CloudTableRepository<AgentJob>>.Instance) { TableName = table };
            TableJobMaintenanceIndex index = new(factory, table);
            TrackedJobOptions settings = Settings(); JobCapabilities capabilities = new(Options.Create(settings));
            CallerContext owner = Caller("owner"); CallerContext writer = Caller("writer");
            DateTimeOffset now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            AgentJob intended = Intent(owner, writer, settings, now);
            AgentJobDomain Domain()
            {
                AgentJobDomain domain = new(new(() => repository), [], index); domain.Initialize(intended.WorkspaceShard, intended.JobId); return domain;
            }
            AgentJob created = await Domain().RegisterAsync(intended, token);
            Assert.IsNotNull(created.ETag);
            Assert.AreEqual(now, created.MaintenanceDueUtc);
            Assert.AreEqual(created.JobId, (await index.ReadDueAsync(created.WorkspaceShard, now, null, token)).Single().JobId);
            AgentJob[] same = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Domain().RegisterAsync(intended, token)));
            Assert.IsTrue(same.All(row => row.JobId == created.JobId));
            AgentJob?[] claims = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ =>
                Domain().ClaimDispatchAsync(Guid.NewGuid().ToString("N"), now, 60, token)));
            Assert.AreEqual(1, claims.Count(row => row is not null)); AgentJob claim = claims.Single(row => row is not null)!;
            Assert.IsEmpty(await index.ReadDueAsync(created.WorkspaceShard, now, null, token));
            RequestFailedException stale = await Assert.ThrowsAsync<RequestFailedException>(async () =>
                _ = await repository.UpdateAsync([created], cancellationToken: token));
            Assert.AreEqual(412, stale.Status);
            RequestFailedException rejectedIndexWrite = await Assert.ThrowsAsync<RequestFailedException>(() =>
                index.WriteAsync(created with { MaintenanceDueUtc = now.AddMinutes(3) }, false, created.MaintenanceDueUtc, token));
            Assert.AreEqual(412, rejectedIndexWrite.Status);
            Assert.AreEqual(claim.LeaseUntilUtc, (await index.ReadDueAsync(created.WorkspaceShard, now.AddMinutes(3), null, token)).Single().DueUtc);
            SubmitJobResultRequest completion = new()
            {
                JobId = created.JobId, CompletionCapability = capabilities.Issue(created), Outcome = JobOutcome.Succeeded,
                Result = JsonSerializer.SerializeToElement(new { summary = "Local synthetic result", data = new { marker = 42 } })
            };
            Task<JobResultReceipt> callback = Domain().SubmitAsync(writer, completion, capabilities, settings, now, token);
            Task<AgentJob> acceptance = Domain().RecordDispatchAsync(claim,
                new(created.TargetAgent, created.HandoffId, DispatchState.Accepted), now, token);
            await Task.WhenAll(callback, acceptance);
            AgentJob stored = (await Domain().ReadCurrentAsync(token))!;
            Assert.AreEqual(JobDispatchState.Accepted, (JobDispatchState)stored.DispatchStateCode);
            Assert.AreEqual(JobResultState.Available, (JobResultState)stored.ResultStateCode);
            Assert.IsTrue((await Domain().SubmitAsync(writer, completion, capabilities, settings, now, token)).Duplicate);
            TableClient rawTable = service.GetTableClient(table);
            TableEntity before = (await rawTable.GetEntityAsync<TableEntity>(stored.WorkspaceShard, stored.JobId, cancellationToken: token)).Value;
            Assert.IsTrue(before.ContainsKey(nameof(AgentJob.RequestJson))); Assert.IsTrue(before.ContainsKey(nameof(AgentJob.ResultJson)));
            Assert.IsFalse(before.Select(pair => pair.Value).OfType<string>().Any(value => value.Contains(completion.CompletionCapability, StringComparison.Ordinal)));
            AgentJob purged = await Domain().MaintainAsync(now.AddDays(31), 30, token);
            Assert.AreEqual(JobResultState.Purged, (JobResultState)purged.ResultStateCode);
            Assert.IsNull(purged.MaintenanceDueUtc);
            Assert.IsEmpty(await index.ReadDueAsync(created.WorkspaceShard, now.AddDays(31), null, token));
            TableEntity after = (await rawTable.GetEntityAsync<TableEntity>(stored.WorkspaceShard, stored.JobId, cancellationToken: token)).Value;
            Assert.IsFalse(after.ContainsKey(nameof(AgentJob.RequestJson)), "Replacement must remove the stored input property, not merge null into it.");
            Assert.IsFalse(after.ContainsKey(nameof(AgentJob.ResultJson)), "Replacement must remove the stored result property.");
            Assert.AreEqual(stored.ResultHash, after.GetString(nameof(AgentJob.ResultHash)));
            Assert.AreEqual(JobResultState.Purged, (JobResultState)(await Domain().RegisterAsync(intended, token)).ResultStateCode);
            Assert.IsNull(await Domain().ClaimDispatchAsync(Guid.NewGuid().ToString("N"), now.AddDays(31), 60, token));
        }
        finally
        {
            using CancellationTokenSource cleanup = new(TimeSpan.FromSeconds(15)); await service.DeleteTableAsync(table, cleanup.Token);
        }
    }

    [TestMethod]
    public async Task IndexedRecoveryKeepsItsTickBoundWithThousandsOfRetainedDeduplicationRows()
    {
        TableServiceClient service = new("UseDevelopmentStorage=true");
        string suffix = Guid.NewGuid().ToString("N");
        string[] tables = ["DueJobs" + suffix, "DueCursors" + suffix, "DueRegistrations" + suffix, "DueGrants" + suffix];
        using CancellationTokenSource timeout = new(TimeSpan.FromMinutes(3));
        CancellationToken token = timeout.Token;
        foreach (string name in tables) { await service.CreateTableAsync(name, token); }
        try
        {
            LocalFactory factory = new(service);
            TableJobMaintenanceIndex index = new(factory, tables[0]);
            CloudTableRepository<AgentJob> jobs = Repository<AgentJob>(factory, tables[0]);
            CloudTableRepository<AgentMaintenance> cursors = Repository<AgentMaintenance>(factory, tables[1]);
            CloudTableRepository<AgentRegistration> registrations = Repository<AgentRegistration>(factory, tables[2]);
            CloudTableRepository<AgentGrant> grants = Repository<AgentGrant>(factory, tables[3]);
            CallerContext owner = Caller("owner"); CallerContext writer = Caller("writer");
            TrackedJobOptions settings = Settings(); settings.MaintenanceMaxRowsPerTick = 2;
            AgentGatewayOptions gateway = new()
            {
                Enabled = true, InternalWorkspaceKey = owner.WorkspaceKey, EnableTrackedJobs = true, EnableTrackedJobAccess = true,
                EnableJobMaintenance = true, CredentialAliases = new() { ["synthetic-token"] = "test-only" }
            };
            DateTimeOffset now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            AgentJob intended = Intent(owner, writer, settings, now.AddMinutes(-2));
            string shard = intended.WorkspaceShard;
            TableClient raw = service.GetTableClient(tables[0]);
            const int historyCount = 4096;
            string historyId = "job_v1_" + shard[^1] + new string('0', 63);
            foreach (int[] group in Enumerable.Range(0, historyCount).Chunk(100))
            {
                await raw.SubmitTransactionAsync(group.Select(i => new TableTransactionAction(TableTransactionActionType.Add,
                    new TableEntity(shard, "job_v1_" + shard[^1] + i.ToString("D63", System.Globalization.CultureInfo.InvariantCulture))
                    { [nameof(AgentJob.ResultStateCode)] = (int)JobResultState.Purged })), token);
            }

            // Rows from the previous build still use the original job key, with no due marker.
            AgentJob legacy = Intent(owner, writer, settings, now.AddMinutes(-1), "legacy-registered");
            await jobs.CreateAsync([legacy], cancellationToken: token);
            await registrations.CreateAsync([new()
            {
                WorkspaceKey = owner.WorkspaceKey, TargetAgent = intended.TargetAgent, Version = 2, Enabled = true,
                ApiChannelId = intended.ApiChannelId, CredentialAlias = intended.CredentialAlias, DisplayName = "Local test",
                ResultSchema = JobWire.ResultSchemaId, ResultWriterPrincipalKey = writer.PrincipalKey
            }], cancellationToken: token);
            await grants.CreateAsync([new()
            {
                CallerPartition = AgentGrant.PartitionFor(owner), TargetAgent = intended.TargetAgent, Version = 2, Enabled = true, CanStartJob = true
            }], cancellationToken: token);

            GenericDomainRepository<AgentJobDomain, AgentJob> jobDomains = new(() => new(new(() => jobs), [], index), new(() => jobs));
            GenericDomainRepository<AgentMaintenanceDomain, AgentMaintenance> maintenanceDomains = new(() => new(new(() => cursors), [], new(() => jobs)), new(() => cursors));
            GenericDomainRepository<AgentRegistrationDomain, AgentRegistration> registrationDomains = new(() => new(new(() => registrations), []), new(() => registrations));
            GenericDomainRepository<AgentGrantDomain, AgentGrant> grantDomains = new(() => new(new(() => grants), []), new(() => grants));
            AgentJobDomain domain = await jobDomains.GetAsync(shard, intended.JobId, cancellationToken: token);
            _ = await domain.RegisterAsync(intended, token);
            AgentJob uncertain = Intent(owner, writer, settings, now.AddMinutes(-2), "uncertain-send");
            AgentJobDomain uncertainDomain = await jobDomains.GetAsync(uncertain.WorkspaceShard, uncertain.JobId, cancellationToken: token);
            _ = await uncertainDomain.RegisterAsync(uncertain, token);
            _ = await uncertainDomain.ClaimDispatchAsync(Guid.NewGuid().ToString("N"), now.AddMinutes(-2), 60, token);

            FixedTime clock = new(now);
            RecordingProvider provider = new();
            AgentJobFlow flow = new(registrationDomains, grantDomains, jobDomains, provider, new JobCapabilities(Options.Create(settings)),
                Options.Create(gateway), Options.Create(settings), clock);
            AgentJobMaintenanceFlow maintenance = new(maintenanceDomains, jobDomains, flow, Options.Create(gateway),
                Options.Create(settings), clock, index: index);
            long? oldestDueLag = null;
            const int boundedTicks = 18;
            for (int tick = 0; tick < boundedTicks; tick++)
            {
                JobMaintenanceReport report = await maintenance.ExecuteAsync(token);
                Assert.IsTrue(report.Pages <= 2 && report.Rows <= 2);
                Assert.AreEqual(0, report.Failures);
                oldestDueLag = Math.Max(oldestDueLag ?? 0, report.OldestDueLagMs ?? 0);
            }
            Assert.IsTrue(oldestDueLag >= TimeSpan.FromMinutes(2).TotalMilliseconds);
            CollectionAssert.Contains(provider.Handoffs, intended.HandoffId);
            Assert.AreEqual(JobDispatchState.Accepted, (await domain.ReadCurrentAsync(token))!.Status().DispatchState);
            Assert.AreEqual(JobDispatchState.Held, (await uncertainDomain.ReadCurrentAsync(token))!.Status().DispatchState);

            for (int tick = 0; tick < boundedTicks; tick++) { _ = await maintenance.ExecuteAsync(token); }
            CollectionAssert.AreEquivalent(new[] { intended.HandoffId, legacy.HandoffId }, provider.Handoffs);
            Assert.AreEqual(JobDispatchState.Accepted,
                (await jobs.RetrieveAsync(legacy.WorkspaceShard, legacy.JobId, cancellationToken: token))!.Status().DispatchState);
            Assert.IsTrue((await raw.GetEntityIfExistsAsync<TableEntity>(shard, historyId, cancellationToken: token)).HasValue);
        }
        finally
        {
            using CancellationTokenSource cleanup = new(TimeSpan.FromSeconds(25));
            foreach (string name in tables) { await service.DeleteTableAsync(name, cleanup.Token); }
        }
    }

    [TestMethod]
    public async Task RealAdapterPagesBoundedPartitionsAndPersistsFencedMaintenanceCursors()
    {
        TableServiceClient service = new("UseDevelopmentStorage=true");
        string jobsTable = "GatewaySweepJobs" + Guid.NewGuid().ToString("N");
        string maintenanceTable = "GatewaySweep" + Guid.NewGuid().ToString("N");
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(90)); CancellationToken token = deadline.Token;
        await service.CreateTableAsync(jobsTable, token); await service.CreateTableAsync(maintenanceTable, token);
        try
        {
            LocalFactory factory = new(service);
            CloudTableRepository<AgentJob> jobs = new(factory, NullLogger<CloudTableRepository<AgentJob>>.Instance) { TableName = jobsTable };
            CloudTableRepository<AgentMaintenance> cursors = new(factory, NullLogger<CloudTableRepository<AgentMaintenance>>.Instance) { TableName = maintenanceTable };
            AgentMaintenanceDomain Domain()
            {
                AgentMaintenanceDomain domain = new(new(() => cursors), [], new(() => jobs)); domain.Initialize("adapter-jobs", "jobs-v1"); return domain;
            }
            DateTimeOffset now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            for (int i = 1; i <= 3; i++)
            {
                AgentJob row = Intent(Caller("owner"), Caller("writer"), Settings(), now) with
                { JobId = "job_v1_0" + i.ToString("x").PadLeft(63, '0'), WorkspaceShard = "adapter-jobs:0" };
                _ = await jobs.CreateAsync([row], cancellationToken: token);
            }
            AgentMaintenance?[] claims = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Domain().ClaimAsync("adapter-jobs", Guid.NewGuid().ToString("N"), now, token)));
            Assert.AreEqual(1, claims.Count(row => row is not null)); AgentMaintenance claim = claims.Single(row => row is not null)!;
            EntityBag<AgentJob> page = await Domain().PageAsync(claim, token);
            Assert.AreEqual(1, page.Count); Assert.IsNotNull(page.ContinuationToken);
            AgentMaintenance checkpoint = (await Domain().CheckpointAsync(claim, page.ContinuationToken, now, false, token))!;
            Assert.IsNotNull(checkpoint.ETag); Assert.AreNotEqual(claim.ETag, checkpoint.ETag);
            EntityBag<AgentJob> next = await Domain().PageAsync(checkpoint, token);
            Assert.AreEqual(1, next.Count); Assert.AreNotEqual(page[0].JobId, next[0].JobId);
            Assert.IsNull(await Domain().CheckpointAsync(claim with { Generation = claim.Generation + 1 }, null, now, false, token));
            AgentMaintenance released = (await Domain().CheckpointAsync(checkpoint, checkpoint.Cursor, now, true, token))!;
            Assert.IsNull(released.LeaseOwner); Assert.AreEqual(checkpoint.Cursor, released.Cursor);
        }
        finally
        {
            using CancellationTokenSource cleanup = new(TimeSpan.FromSeconds(15));
            await service.DeleteTableAsync(jobsTable, cleanup.Token); await service.DeleteTableAsync(maintenanceTable, cleanup.Token);
        }
    }

    [TestMethod]
    public void ActualJobCompositionIsRegisteredButDisabledWithoutProvisionedJobTablesOrKeys()
    {
        using IServiceScope scope = IntegrationHostFixture.Host.Services.CreateScope(); IServiceProvider services = scope.ServiceProvider;
        Assert.IsInstanceOfType<CloudTableRepository<AgentJob>>(services.GetRequiredService<IRepository<AgentJob>>());
        Assert.IsInstanceOfType<CloudTableRepository<AgentMaintenance>>(services.GetRequiredService<IRepository<AgentMaintenance>>());
        services.GetRequiredService<IDomainRepository<AgentJobDomain, AgentJob>>();
        services.GetRequiredService<IDomainRepository<AgentMaintenanceDomain, AgentMaintenance>>();
        services.GetRequiredService<AgentJobFlow>(); services.GetRequiredService<AgentJobMaintenanceFlow>(); services.GetRequiredService<AgentJobTools>();
        Assert.IsInstanceOfType<TableJobMaintenanceIndex>(services.GetRequiredService<IJobMaintenanceIndex>());
        services.GetRequiredService<IJobCapabilities>(); services.GetRequiredService<IOptions<TrackedJobOptions>>().Value.ToString();
        AgentGatewayOptions options = services.GetRequiredService<IOptions<AgentGatewayOptions>>().Value;
        Assert.IsFalse(options.EnableTrackedJobs); Assert.IsFalse(options.EnableTrackedJobAccess); Assert.IsFalse(options.EnableJobMaintenance);
    }

    private static TrackedJobOptions Settings() => new()
    {
        IdentityKey = Convert.ToBase64String(Enumerable.Repeat((byte)17, 32).ToArray()), ActiveSigningKeyVersion = "key-v1",
        SigningKeys = new() { ["key-v1"] = Convert.ToBase64String(Enumerable.Repeat((byte)34, 32).ToArray()) }
    };
    private static CallerContext Caller(string subject) => CallerContext.FromValidatedClaims("adapter-jobs", "issuer", "tenant", subject, "client", true);
    private static AgentJob Intent(CallerContext owner, CallerContext writer, TrackedJobOptions settings, DateTimeOffset now, string handoff = "integration-job")
    {
        string id = AgentJob.Identity(owner, "research-v1", handoff, settings.IdentityKey);
        string json = JsonSerializer.Serialize(new StartAgentJobRequest
        {
            TargetAgent = "research-v1", HandoffId = handoff, Input = new() { Task = "Synthetic local work" },
            ResultSchema = JobWire.ResultSchemaId, CompletionMode = JobCompletionMode.StoreOnly
        }, GatewayJson.Options);
        return new()
        {
            WorkspaceShard = AgentJob.PartitionFor(owner.WorkspaceKey, id), JobId = id, WorkspaceKey = owner.WorkspaceKey,
            InitiatorPrincipalKey = owner.PrincipalKey, TargetAgent = "research-v1", HandoffId = handoff,
            RequestJson = json, RequestFingerprint = JobWire.Hash(json), ApiChannelId = "agtch_synthetic", CredentialAlias = "synthetic-token",
            ResultSchema = JobWire.ResultSchemaId, ResultWriterPrincipalKey = writer.PrincipalKey, SigningKeyVersion = "key-v1",
            CapabilityNonce = Guid.NewGuid().ToString("N"), CreatedUtc = now, ResultDeadlineUtc = now.AddDays(1), CapabilityExpiresUtc = now.AddDays(1).AddHours(1)
        };
    }
    private static CloudTableRepository<T> Repository<T>(IAzureTableClientFactory factory, string table) where T : class, new() =>
        new(factory, NullLogger<CloudTableRepository<T>>.Instance) { TableName = table };

    private sealed class RecordingProvider : IWorkspaceAgentClient
    {
        public List<string> Handoffs { get; } = [];

        public Task<DispatchAgentResult> DispatchAsync(PreparedDispatch request, string credential, CancellationToken cancellationToken)
        {
            Handoffs.Add(request.HandoffId);
            return Task.FromResult(new DispatchAgentResult(request.TargetAgent, request.HandoffId, DispatchState.Accepted));
        }
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
    private sealed class LocalFactory(TableServiceClient service) : IAzureTableClientFactory
    {
        public Task<TableServiceClient> CreateClientAsync(IEnumerable<DatabasePermissions> permissions, string table, string? partition = null,
            CancellationToken cancellationToken = default) => Task.FromResult(service);
    }
}
