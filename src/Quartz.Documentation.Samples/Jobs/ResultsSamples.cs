using System.Collections.Concurrent;

using Microsoft.Extensions.Logging;

namespace Quartz.Documentation.Samples.JobPages;

/// <summary>
/// Samples for docs/_content/docs/4.x/jobs/results.md.
/// </summary>
public static class ResultsSamples
{
    public interface IReservations
    {
        ValueTask<int> ReleaseStale(CancellationToken cancellationToken);
    }

    public interface IInvoices
    {
        ValueTask<List<string>> Tenants(CancellationToken cancellationToken);

        ValueTask<int> Send(string tenant, CancellationToken cancellationToken);
    }

    #region sample_jobs_results_report

    public sealed class ReleaseReservations(IReservations reservations) : IJob
    {
        public async ValueTask Execute(
            IJobExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            int released = await reservations.ReleaseStale(cancellationToken);

            context.Result = released == 0
                ? JobRunReport.Skipped("nothing to release")
                : JobRunReport.Succeeded($"released {released}").With("released", released);
        }
    }

    #endregion

    #region sample_jobs_results_items

    public sealed class SendInvoices(IInvoices invoices) : IJob
    {
        public async ValueTask Execute(
            IJobExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            List<JobRunItem> items = [];
            try
            {
                foreach (string tenant in await invoices.Tenants(cancellationToken))
                {
                    try
                    {
                        int sent = await invoices.Send(tenant, cancellationToken);
                        items.Add(JobRunItem.Succeeded(tenant, $"{sent} sent"));
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        items.Add(JobRunItem.Failed(tenant, e.Message));
                    }
                }
            }
            finally
            {
                // also when the run is canceled, with the tenants it finished
                context.Result = JobRunReport.FromItems(items, "nightly invoices");
            }
        }
    }

    #endregion

    public static void ItemsOnSuccess(IJobExecutionContext context, List<JobRunItem> items)
    {
        #region sample_jobs_results_items_success

        context.Result = JobRunReport.Succeeded("nightly invoices") with { Items = items };

        #endregion
    }

    #region sample_jobs_results_listener

    public sealed class FailureListener(ILogger<FailureListener> logger) : IJobListener
    {
        public ValueTask JobWasExecuted(
            IJobExecutionContext context,
            JobExecutionException? jobException,
            CancellationToken cancellationToken = default)
        {
            if (jobException?.InnerException is JobReportedFailureException reported)
            {
                logger.LogWarning("{Job}: {Why}", context.JobDetail.Key, reported.Message);
            }

            return ValueTask.CompletedTask;
        }
    }

    #endregion
}
