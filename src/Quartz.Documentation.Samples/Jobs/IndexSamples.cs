using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Quartz.Documentation.Samples.JobPages;

/// <summary>
/// Samples for docs/_content/docs/4.x/jobs/index.md.
/// </summary>
public static class IndexSamples
{
    public interface ICartStore
    {
        ValueTask<int> DeleteExpired(CancellationToken cancellationToken);
    }

    public interface ISearchIndex
    {
        ValueTask Rebuild(CancellationToken cancellationToken);
    }

    #region sample_jobs_index_job

    // ExpireCarts.cs
    public sealed class ExpireCarts(ICartStore carts, ILogger<ExpireCarts> logger) : IJob
    {
        public async ValueTask Execute(
            IJobExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            int expired = await carts.DeleteExpired(cancellationToken);
            logger.LogInformation("Deleted {Count} expired carts", expired);
        }
    }

    #endregion

    #region sample_jobs_index_no_overlap

    [DisallowConcurrentExecution]
    public sealed class RebuildSearchIndex(ISearchIndex index) : IJob
    {
        public ValueTask Execute(
            IJobExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            return index.Rebuild(cancellationToken);
        }
    }

    #endregion

    public static void Durable(IHostApplicationBuilder builder)
    {
        #region sample_jobs_index_durable

        builder.AddQuartz(q => q.AddJob<RebuildSearchIndex>(job => job
            .WithIdentity("rebuild-search-index")
            .StoreDurably()));

        #endregion
    }

    public static void Throwing(Exception exception)
    {
        #region sample_jobs_index_unschedule

        throw new JobExecutionException(exception) { UnscheduleFiringTrigger = true };

        #endregion
    }
}
