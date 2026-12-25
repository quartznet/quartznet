using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Quartz.Documentation.Samples.JobPages;

/// <summary>
/// Samples for docs/_content/docs/4.x/jobs/run-once.md.
/// </summary>
public static class RunOnceSamples
{
    public interface IInvoices
    {
        ValueTask Remind(string invoiceId, string customerId, CancellationToken cancellationToken);
    }

    #region sample_jobs_run_once_job

    public sealed record Reminder(string InvoiceId, string CustomerId);

    public sealed class SendReminder(IInvoices invoices) : IJob<Reminder>
    {
        public ValueTask Execute(
            IJobExecutionContext context,
            Reminder input,
            CancellationToken cancellationToken = default)
        {
            return invoices.Remind(input.InvoiceId, input.CustomerId, cancellationToken);
        }
    }

    #endregion

    #region sample_jobs_run_once_schedule

    public sealed class Invoicing(IScheduler scheduler)
    {
        public async ValueTask InvoiceSent(Reminder reminder, CancellationToken cancellationToken)
        {
            await scheduler.ScheduleJob<SendReminder, Reminder>(
                reminder,
                TimeSpan.FromDays(7),
                new OneOffJobOptions
                {
                    Name = $"reminder-{reminder.InvoiceId}",
                    Group = $"customer-{reminder.CustomerId}"
                },
                cancellationToken);
        }

        public async ValueTask InvoicePaid(Reminder reminder, CancellationToken cancellationToken)
        {
            await scheduler.UnscheduleJob(
                new TriggerKey(
                    $"reminder-{reminder.InvoiceId}",
                    $"customer-{reminder.CustomerId}"),
                cancellationToken);
        }
    }

    #endregion

    public static async ValueTask Conflict(
        IScheduler scheduler,
        Reminder reminder,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        #region sample_jobs_run_once_conflict

        ScheduledOneOffJob scheduled = await scheduler.ScheduleJob<SendReminder, Reminder>(
            reminder,
            TimeSpan.FromMinutes(5),
            new OneOffJobOptions
            {
                Name = $"reminder-{reminder.InvoiceId}",
                OnConflict = TriggerConflict.Keep
            },
            cancellationToken);

        if (scheduled.Outcome == ScheduleOutcome.Kept)
        {
            logger.LogInformation("Already planned for {At}", scheduled.FirstFireTimeUtc);
        }

        #endregion
    }

    public static async ValueTask CancelGroup(
        IScheduler scheduler,
        string customerId,
        CancellationToken cancellationToken)
    {
        #region sample_jobs_run_once_cancel_group

        List<TriggerKey> canceled = await scheduler.UnscheduleJobs(
            GroupMatcher<TriggerKey>.GroupEquals($"customer-{customerId}"),
            cancellationToken);

        #endregion
    }

    public static async ValueTask Continue(
        IScheduler scheduler,
        Reminder reminder,
        CancellationToken cancellationToken)
    {
        #region sample_jobs_run_once_after

        ScheduledOneOffJob first = await scheduler.ScheduleJob<SendReminder, Reminder>(
            reminder,
            TimeSpan.FromMinutes(5),
            cancellationToken: cancellationToken);

        await scheduler.ScheduleJob<CloseReminder, Reminder>(
            reminder,
            Continuation.After(first.TriggerKey),
            cancellationToken: cancellationToken);

        #endregion
    }

    public sealed class CloseReminder : IJob<Reminder>
    {
        public ValueTask Execute(
            IJobExecutionContext context,
            Reminder input,
            CancellationToken cancellationToken = default) => default;
    }

    public static async ValueTask TriggerStored(
        IScheduler scheduler,
        Reminder reminder,
        CancellationToken cancellationToken)
    {
        #region sample_jobs_run_once_trigger

        // a stored job, with its own data
        await scheduler.TriggerJob(new JobKey("rebuild-search-index"), cancellationToken);

        // a stored IJob<Reminder>, with an input for this run
        TriggerKey run = await scheduler.TriggerJob(
            new JobKey("send-reminder"),
            reminder,
            cancellationToken);

        #endregion
    }

    public static void Wait(WebApplication app)
    {
        #region sample_jobs_run_once_wait

        app.MapPost("/reports/{name}/run", async (
            string name,
            IScheduler scheduler,
            CancellationToken cancellationToken) =>
        {
            FiringResult result = await scheduler.TriggerJobAndWait(
                new JobKey(name, "reports"),
                TimeSpan.FromSeconds(30),
                cancellationToken);

            return result switch
            {
                { Status: FiringWaitStatus.Pending } =>
                    Results.Accepted($"/reports/runs/{result.TriggerKey.Name}"),
                { Outcome: ExecutionOutcome.Succeeded } => Results.Ok(),
                _ => Results.Problem(result.Execution?.ExceptionMessage ?? result.Message)
            };
        });

        app.MapGet("/reports/runs/{run}", async (
            string run,
            IScheduler scheduler,
            CancellationToken cancellationToken) =>
        {
            // a wait of zero looks once
            FiringResult result = await scheduler.WaitForFiring(
                new TriggerKey(run),
                TimeSpan.Zero,
                cancellationToken);

            return Results.Ok(new { result.Status, result.Outcome });
        });

        #endregion
    }

    public static void RequestedBy(WebApplication app)
    {
        #region sample_jobs_run_once_requested_by

        app.MapPost("/admin/jobs/{name}/run", async (
            string name,
            HttpContext http,
            IScheduler scheduler,
            CancellationToken cancellationToken) =>
        {
            await scheduler.TriggerJob(
                new JobKey(name),
                new TriggerJobOptions { RequestedBy = http.User.Identity?.Name },
                cancellationToken);
        });

        #endregion
    }

    public static async ValueTask NamedKey(
        IScheduler scheduler,
        string requestId,
        CancellationToken cancellationToken)
    {
        #region sample_jobs_run_once_named_key

        TriggerKey run = new(requestId, "report-requests");
        try
        {
            await scheduler.TriggerJob(
                new JobKey("monthly", "reports"),
                new TriggerJobOptions { TriggerKey = run },
                cancellationToken);
        }
        catch (ObjectAlreadyExistsException)
        {
            // the first request is still waiting or running
        }

        #endregion
    }

    public static void AtStartup(IHostApplicationBuilder builder)
    {
        #region sample_jobs_run_once_startup

        builder.AddQuartz(q =>
        {
            q.ScheduleJob<IndexSamples.RebuildSearchIndex>(
                trigger => trigger
                    .WithIdentity("rebuild-search-index-nightly")
                    .WithCronSchedule("0 0 3 * * ?"),
                job => job.WithIdentity("rebuild-search-index"));

            q.RunAtStartup(new JobKey("rebuild-search-index"));
        });

        #endregion
    }

    public static async ValueTask ByHand(IScheduler scheduler, CancellationToken cancellationToken)
    {
        #region sample_jobs_run_once_builders

        IJobDetail job = JobBuilder.Create<IndexSamples.ExpireCarts>()
            .WithIdentity("expire-carts-once")
            .Build();

        ITrigger trigger = TriggerBuilder.Create(scheduler.TimeProvider)
            .WithIdentity("expire-carts-once")
            .StartAt(scheduler.TimeProvider.GetUtcNow().AddMinutes(5))
            .Build();

        await scheduler.ScheduleJob(
            job,
            trigger,
            cancellationToken: cancellationToken);

        #endregion
    }
}
