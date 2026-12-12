using Niobium.AI.Agent.Driver.Contracts;
using Niobium.AI.Agent.Driver.Core.Entities;

namespace Niobium.AI.Agent.Driver.Core.Jobs;

public sealed record JobMaintenanceWork(string WorkspaceShard, string JobId, DateTimeOffset? DueUtc, string? IndexETag);

/// <summary>The index is derived from the job. A job write and index change commit together.</summary>
public interface IJobMaintenanceIndex
{
    Task WriteAsync(AgentJob intended, bool create, DateTimeOffset? previousDue, CancellationToken token);
    Task<EntityBag<JobMaintenanceWork>> ReadDueAsync(string shard, DateTimeOffset now, string? cursor, CancellationToken token);
    Task<EntityBag<JobMaintenanceWork>> ReadBackfillAsync(string shard, string? cursor, CancellationToken token);
    Task RemoveStaleAsync(JobMaintenanceWork work, CancellationToken token);
}

internal static class JobMaintenanceSchedule
{
    public static DateTimeOffset? NextDue(AgentJob job)
    {
        if (job.ResultStateCode == (int)JobResultState.Purged) { return null; }

        DateTimeOffset? due = job.ResultStateCode == (int)JobResultState.Pending
            ? (job.IsUnsentRegistration() ? job.CreatedUtc : job.ResultDeadlineUtc) : null;
        if (job.DispatchStateCode == (int)JobDispatchState.Sending)
        { due = Earliest(due, job.LeaseUntilUtc ?? job.CreatedUtc); }
        if (job.ContinuationStateCode == (int)JobContinuationState.Sending)
        { due = Earliest(due, job.ContinuationLeaseUntilUtc ?? job.CreatedUtc); }
        if (job.ContinuationStateCode == (int)JobContinuationState.Pending)
        { due = Earliest(due, Latest(job.CreatedUtc, job.ResultReceivedUtc ?? job.CreatedUtc)); }

        DateTimeOffset observation = Latest(job.NextPollUtc ?? job.CreatedUtc, job.PollLeaseUntilUtc ?? job.CreatedUtc);
        if (job.CanObserve(observation)) { due = Earliest(due, observation); }

        if (job.DispatchStateCode is (int)JobDispatchState.Accepted or (int)JobDispatchState.Rejected)
        {
            if (job.ResultStateCode == (int)JobResultState.DeadlineExceeded)
            { due = Earliest(due, job.CapabilityExpiresUtc); }
            if (job.ContinuationStateCode is (int)JobContinuationState.NotRequested or (int)JobContinuationState.Accepted
                && job.ResultStateCode is (int)JobResultState.Available or (int)JobResultState.ClosedWithoutResult
                && job.PayloadPurgeAfterUtc is DateTimeOffset purge)
            { due = Earliest(due, Latest(purge, job.CapabilityExpiresUtc)); }
        }
        return due;
    }

    private static DateTimeOffset Earliest(DateTimeOffset? a, DateTimeOffset b) => a is DateTimeOffset first && first < b ? first : b;
    private static DateTimeOffset Latest(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;
}
