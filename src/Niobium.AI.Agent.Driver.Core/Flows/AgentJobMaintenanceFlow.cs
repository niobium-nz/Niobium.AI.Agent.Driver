using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Options;
using Niobium.AI.Agent.Driver.Contracts;
using Niobium.AI.Agent.Driver.Core.Domains;
using Niobium.AI.Agent.Driver.Core.Entities;
using Niobium.AI.Agent.Driver.Core.Jobs;

namespace Niobium.AI.Agent.Driver.Core.Flows;

public sealed record JobMaintenanceReport(int Pages, int Rows, int Actions, int Failures, long DurationMs, long? OldestDueLagMs = null);

/// <summary>Bounded maintenance. Expired/unknown sends are held, never treated as proof of non-delivery.</summary>
public sealed class AgentJobMaintenanceFlow(
    IDomainRepository<AgentMaintenanceDomain, AgentMaintenance> cursors,
    IDomainRepository<AgentJobDomain, AgentJob> jobs, AgentJobFlow dispatch,
    IOptions<AgentGatewayOptions> gateway, IOptions<TrackedJobOptions> settings, TimeProvider clock,
    AgentJobFollowUpFlow? followUps = null, IJobMaintenanceIndex? index = null)
{
    public async Task<JobMaintenanceReport> ExecuteAsync(CancellationToken cancellationToken)
    {
        AgentGatewayOptions options = gateway.Value;
        if (!options.Enabled || !options.EnableTrackedJobAccess || !options.EnableJobMaintenance) { return new(0, 0, 0, 0, 0); }
        if (!options.IsValid() || !settings.Value.IsValid()) { throw new JobException(JobError.ConfigurationUnavailable); }
        using CancellationTokenSource budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(TimeSpan.FromSeconds(settings.Value.MaintenanceBudgetSeconds));
        Stopwatch elapsed = Stopwatch.StartNew();
        string sweep = index is null ? AgentMaintenance.LegacySweep : AgentMaintenance.DueSweep;
        AgentMaintenanceDomain cursor = await cursors.GetAsync(options.InternalWorkspaceKey, sweep, forceLoad: true, cancellationToken: budget.Token);
        AgentMaintenance? claim = await cursor.ClaimAsync(options.InternalWorkspaceKey, Guid.NewGuid().ToString("N"), clock.GetUtcNow(), budget.Token);
        if (claim is null) { return new(0, 0, 0, 0, elapsed.ElapsedMilliseconds); }
        int limit = settings.Value.MaintenanceMaxRowsPerTick;
        // Give backfill a separate page within the existing budget. A single-page budget alternates sweeps.
        int dueLimit = index is null ? limit : limit == 1 ? (int)(claim.Generation % 2) : limit - 1;
        MaintenanceCounts counts = new();
        try
        {
            await SweepAsync(cursor, claim, dueLimit, counts, budget.Token);
            if (index is not null && counts.Pages < limit && !budget.IsCancellationRequested)
            {
                AgentMaintenanceDomain backfill = await cursors.GetAsync(options.InternalWorkspaceKey, AgentMaintenance.BackfillSweep,
                    forceLoad: true, cancellationToken: budget.Token);
                AgentMaintenance? backfillClaim = await backfill.ClaimAsync(options.InternalWorkspaceKey, Guid.NewGuid().ToString("N"),
                    clock.GetUtcNow(), budget.Token);
                if (backfillClaim is not null) { await SweepAsync(backfill, backfillClaim, 1, counts, budget.Token); }
            }
        }
        catch (OperationCanceledException) when (budget.IsCancellationRequested) { }
        return new(counts.Pages, counts.Rows, counts.Actions, counts.Failures, elapsed.ElapsedMilliseconds, counts.OldestDueLagMs);
    }

    private async Task SweepAsync(AgentMaintenanceDomain cursor, AgentMaintenance claim, int pages,
        MaintenanceCounts counts, CancellationToken token)
    {
        try
        {
            for (int pageNumber = 0; pageNumber < pages && !token.IsCancellationRequested; pageNumber++)
            {
                EntityBag<JobMaintenanceWork> page = await ReadPageAsync(cursor, claim, token);
                if (page.Count > 1) { throw new JobException(JobError.ConfigurationUnavailable); }
                counts.Pages++;
                foreach (JobMaintenanceWork work in page)
                {
                    counts.Rows++;
                    try { await ProcessAsync(claim, work, counts, token); }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                    catch (Exception) { counts.Failures++; }
                }
                AgentMaintenance? checkpoint = await cursor.CheckpointAsync(claim, page.ContinuationToken, clock.GetUtcNow(), false, token);
                if (checkpoint is null) { break; }
                claim = checkpoint;
            }
        }
        finally
        {
            if (!token.IsCancellationRequested)
            { _ = await cursor.CheckpointAsync(claim, claim.Cursor, clock.GetUtcNow(), true, token); }
        }
    }

    private async Task<EntityBag<JobMaintenanceWork>> ReadPageAsync(AgentMaintenanceDomain cursor, AgentMaintenance claim, CancellationToken token)
    {
        if (index is null)
        {
            EntityBag<AgentJob> page = await cursor.PageAsync(claim, token);
            return new(page.Select(row => new JobMaintenanceWork(row.WorkspaceShard, row.JobId, null, null)).ToArray(), page.ContinuationToken);
        }
        string shard = claim.WorkspaceKey + ":" + claim.Shard.ToString("x", CultureInfo.InvariantCulture);
        return claim.SweepName == AgentMaintenance.DueSweep
            ? await index.ReadDueAsync(shard, clock.GetUtcNow(), claim.Cursor, token)
            : await index.ReadBackfillAsync(shard, claim.Cursor, token);
    }

    private async Task ProcessAsync(AgentMaintenance claim, JobMaintenanceWork work, MaintenanceCounts counts, CancellationToken token)
    {
        if (work.WorkspaceShard != AgentJob.PartitionFor(claim.WorkspaceKey, work.JobId)) { throw new JobException(JobError.JobUnavailable); }
        AgentJobDomain domain = await jobs.GetAsync(work.WorkspaceShard, work.JobId, forceLoad: true, cancellationToken: token);
        AgentJob? snapshot = await domain.ReadCurrentAsync(token);
        if (claim.SweepName == AgentMaintenance.BackfillSweep)
        {
            if (snapshot is not null && await domain.IndexExistingAsync(snapshot, token)) { counts.Actions++; }
            return;
        }
        if (claim.SweepName == AgentMaintenance.DueSweep)
        {
            DateTimeOffset due = work.DueUtc ?? throw new JobException(JobError.JobUnavailable);
            if (snapshot?.MaintenanceDueUtc != due)
            {
                await index!.RemoveStaleAsync(work, token);
                return;
            }
            long lagMs = Math.Max(0, (long)(clock.GetUtcNow() - due).TotalMilliseconds);
            counts.OldestDueLagMs = Math.Max(counts.OldestDueLagMs ?? 0, lagMs);
        }
        if (snapshot is null) { throw new JobException(JobError.JobUnavailable); }
        AgentGatewayOptions options = gateway.Value;
        AgentJob maintained = await domain.MaintainAsync(clock.GetUtcNow(), settings.Value.PayloadRetentionDays, token);
        if (maintained != snapshot) { counts.Actions++; }
        if (options.EnableTrackedJobs && maintained.IsUnsentRegistration())
        {
            AgentJob sent = await dispatch.DispatchRegisteredAsync(maintained, token);
            if (sent != maintained) { counts.Actions++; }
            maintained = sent;
        }
        if (options.EnableParentContinuation || options.EnableProviderRunPolling)
        {
            if (followUps is null) { throw new JobException(JobError.ConfigurationUnavailable); }
            AgentJob followed = await followUps.ExecuteAsync(maintained, token);
            if (followed != maintained) { counts.Actions++; }
        }
    }

    private sealed class MaintenanceCounts
    {
        public int Pages { get; set; }
        public int Rows { get; set; }
        public int Actions { get; set; }
        public int Failures { get; set; }
        public long? OldestDueLagMs { get; set; }
    }
}
