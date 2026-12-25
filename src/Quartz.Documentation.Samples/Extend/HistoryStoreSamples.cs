using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using Quartz.Extensibility;

namespace Quartz.Documentation.Samples.Extend;

/// <summary>
/// Samples for docs/_content/docs/4.x/extend/history-store.md.
/// </summary>
public static class HistoryStoreSamples
{
    #region sample_extend_history_store_store

    public sealed class AuditHistoryStore(IAuditLog log) : IExecutionHistoryStore
    {
        public ValueTask AddExecution(
            ExecutionHistoryEntry entry,
            CancellationToken cancellationToken = default)
        {
            return log.Write(entry, cancellationToken);
        }

        public async ValueTask<PagedResult<ExecutionHistoryEntry>> QueryExecutions(
            ExecutionHistoryQuery query,
            CancellationToken cancellationToken = default)
        {
            // one row more than asked for tells whether there is another page
            List<ExecutionHistoryEntry> rows = await log.FindRuns(
                query, limit: query.Take + 1L, cancellationToken);
            int? total = query.IncludeTotalCount
                ? await log.CountRuns(query, cancellationToken)
                : null;

            return new PagedResult<ExecutionHistoryEntry>(
                rows.Take(query.Take).ToList(), rows.Count > query.Take, total);
        }

        public ValueTask AddMisfire(
            MisfireHistoryEntry entry,
            CancellationToken cancellationToken = default)
        {
            return log.Write(entry, cancellationToken);
        }

        public async ValueTask<PagedResult<MisfireHistoryEntry>> QueryMisfires(
            MisfireHistoryQuery query,
            CancellationToken cancellationToken = default)
        {
            List<MisfireHistoryEntry> rows = await log.FindMisfires(
                query, limit: query.Take + 1L, cancellationToken);
            int? total = query.IncludeTotalCount
                ? await log.CountMisfires(query, cancellationToken)
                : null;

            return new PagedResult<MisfireHistoryEntry>(
                rows.Take(query.Take).ToList(), rows.Count > query.Take, total);
        }

        public ValueTask<int> CountMisfires(
            string schedulerName,
            DateTimeOffset since,
            CancellationToken cancellationToken = default)
        {
            return log.CountMissed(schedulerName, since, cancellationToken);
        }
    }

    #endregion

    public static void Register(IHostApplicationBuilder builder)
    {
        #region sample_extend_history_store_register

        // Program.cs
        builder.Services.AddSingleton<IExecutionHistoryStore, AuditHistoryStore>();
        builder.Services.AddQuartzExecutionHistory();

        #endregion
    }

    public interface IAuditLog
    {
        ValueTask Write(object entry, CancellationToken cancellationToken);

        ValueTask<List<ExecutionHistoryEntry>> FindRuns(
            ExecutionHistoryQuery query, long limit, CancellationToken cancellationToken);

        ValueTask<int> CountRuns(
            ExecutionHistoryQuery query, CancellationToken cancellationToken);

        ValueTask<List<MisfireHistoryEntry>> FindMisfires(
            MisfireHistoryQuery query, long limit, CancellationToken cancellationToken);

        ValueTask<int> CountMisfires(
            MisfireHistoryQuery query, CancellationToken cancellationToken);

        ValueTask<int> CountMissed(
            string schedulerName, DateTimeOffset since, CancellationToken cancellationToken);
    }
}
