using System.Globalization;
using System.Reflection;
using Azure;
using Azure.Data.Tables;
using Niobium.AI.Agent.Driver.Contracts;
using Niobium.AI.Agent.Driver.Core.Entities;
using Niobium.AI.Agent.Driver.Core.Jobs;
using Niobium.Database.StorageTable;

namespace Niobium.AI.Agent.Driver.Server.Integration;

/// <summary>Job rows and compact due markers share the existing job table and partition.</summary>
public sealed class TableJobMaintenanceIndex(IAzureTableClientFactory factory, string tableName = nameof(AgentJob)) : IJobMaintenanceIndex
{
    private const string DuePrefix = "due_v1_";
    private const string JobPrefix = "job_v1_";
    private static readonly IReadOnlyDictionary<string, PropertyInfo> Mapping = EntityMappingHelper.GetMapping(typeof(AgentJob));

    public async Task WriteAsync(AgentJob intended, bool create, DateTimeOffset? previousDue, CancellationToken token)
    {
        if (!create && (string.IsNullOrEmpty(intended.ETag) || intended.ETag == "*"))
        { throw new JobException(JobError.StorageConflict); }

        TableEntity primary = new(intended.WorkspaceShard, intended.JobId);
        foreach ((string name, PropertyInfo property) in Mapping)
        {
            if (name is nameof(TableEntity.PartitionKey) or nameof(TableEntity.RowKey) or nameof(TableEntity.ETag) or nameof(TableEntity.Timestamp))
            { continue; }
            object? value = property.GetValue(intended);
            if (value is not null) { primary.Add(name, value); }
        }

        List<TableTransactionAction> actions = [create
            ? new(TableTransactionActionType.Add, primary)
            : new(TableTransactionActionType.UpdateReplace, primary, new ETag(intended.ETag!))];
        List<DatabasePermissions> permissions = [create ? DatabasePermissions.Add : DatabasePermissions.Update];
        if (intended.MaintenanceDueUtc is DateTimeOffset due)
        {
            actions.Add(new(TableTransactionActionType.UpsertReplace, new TableEntity(intended.WorkspaceShard, DueKey(due, intended.JobId))));
            permissions.Add(DatabasePermissions.Add);
            permissions.Add(DatabasePermissions.Update);
        }
        if (previousDue is DateTimeOffset previous && previous != intended.MaintenanceDueUtc)
        {
            // This is a derived marker. Its deletion is guarded by the job's conditional replacement in the same transaction.
            actions.Add(new(TableTransactionActionType.Delete, new TableEntity(intended.WorkspaceShard, DueKey(previous, intended.JobId)), ETag.All));
            permissions.Add(DatabasePermissions.Delete);
        }
        TableClient table = await ConnectAsync(permissions.Distinct(), intended.WorkspaceShard, token);
        await table.SubmitTransactionAsync(actions, token);
    }

    public async Task<EntityBag<JobMaintenanceWork>> ReadDueAsync(string shard, DateTimeOffset now, string? cursor, CancellationToken token)
    {
        string end = DuePrefix + "~";
        string filter = TableClient.CreateQueryFilter($"PartitionKey eq {shard} and RowKey ge {DuePrefix} and RowKey lt {end}");
        Page<TableEntity>? page = await ReadPageAsync(shard, filter, [nameof(TableEntity.RowKey)], cursor, token);
        if (page is null) { return new([], null); }
        if (page.Values.Count == 0) { return new([], page.ContinuationToken); }
        TableEntity marker = page.Values[0];
        string key = marker.RowKey;
        const int ticksLength = 19;
        int separator = DuePrefix.Length + ticksLength;
        if (key.Length <= separator || key[separator] != '_'
            || !long.TryParse(key.AsSpan(DuePrefix.Length, ticksLength), NumberStyles.None, CultureInfo.InvariantCulture, out long ticks)
            || ticks > DateTimeOffset.MaxValue.UtcTicks)
        { return new([new(shard, "", null, null)], page.ContinuationToken); }

        DateTimeOffset due = new(ticks, TimeSpan.Zero);
        // Future markers sort after every due marker in this shard.
        return due > now ? new([], null)
            : new([new(shard, key[(separator + 1)..], due, marker.ETag.ToString())], page.ContinuationToken);
    }

    public async Task<EntityBag<JobMaintenanceWork>> ReadBackfillAsync(string shard, string? cursor, CancellationToken token)
    {
        string end = JobPrefix + "~";
        int purged = (int)JobResultState.Purged;
        string filter = TableClient.CreateQueryFilter($"PartitionKey eq {shard} and RowKey ge {JobPrefix} and RowKey lt {end} and ResultStateCode ne {purged}");
        Page<TableEntity>? page = await ReadPageAsync(shard, filter, [nameof(TableEntity.RowKey), nameof(AgentJob.MaintenanceIndexed)], cursor, token);
        if (page is null) { return new([], null); }
        JobMaintenanceWork[] rows = page.Values.Where(row => row.GetBoolean(nameof(AgentJob.MaintenanceIndexed)) != true)
            .Select(row => new JobMaintenanceWork(shard, row.RowKey, null, null)).ToArray();
        return new(rows, page.ContinuationToken);
    }

    public async Task RemoveStaleAsync(JobMaintenanceWork work, CancellationToken token)
    {
        if (work.DueUtc is not DateTimeOffset due || string.IsNullOrEmpty(work.IndexETag) || work.IndexETag == "*")
        { throw new JobException(JobError.StorageConflict); }
        TableClient table = await ConnectAsync([DatabasePermissions.Delete], work.WorkspaceShard, token);
        try { await table.DeleteEntityAsync(work.WorkspaceShard, DueKey(due, work.JobId), new ETag(work.IndexETag), token); }
        catch (RequestFailedException error) when (error.Status is 404 or 412) { }
    }

    private static string DueKey(DateTimeOffset due, string jobId) =>
        DuePrefix + due.UtcTicks.ToString("D19", CultureInfo.InvariantCulture) + "_" + jobId;

    private async Task<Page<TableEntity>?> ReadPageAsync(string shard, string filter, string[] select, string? cursor, CancellationToken token)
    {
        TableClient table = await ConnectAsync([DatabasePermissions.Query], shard, token);
        await using IAsyncEnumerator<Page<TableEntity>> pages = table.QueryAsync<TableEntity>(filter, maxPerPage: 1, select: select,
            cancellationToken: token).AsPages(cursor, pageSizeHint: 1).GetAsyncEnumerator(token);
        return await pages.MoveNextAsync() ? pages.Current : null;
    }

    private async Task<TableClient> ConnectAsync(IEnumerable<DatabasePermissions> permissions, string shard, CancellationToken token)
    {
        TableServiceClient service = await factory.CreateClientAsync(permissions, tableName, shard, token);
        return service.GetTableClient(tableName);
    }
}
