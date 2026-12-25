using Quartz.Extensibility;
using Quartz.Impl;

namespace Quartz.Documentation.Samples.JobPages;

/// <summary>
/// Samples for docs/_content/docs/4.x/jobs/testing.md. The blocks there that assert or that use a
/// <c>FakeTimeProvider</c> are typed into the page: this project takes no test packages.
/// </summary>
public static class TestingSamples
{
    public interface IOrders
    {
        ValueTask Import(string source, CancellationToken cancellationToken);
    }

    public sealed class ImportOrders(IOrders orders) : IJob<string>
    {
        public ValueTask Execute(
            IJobExecutionContext context,
            string input,
            CancellationToken cancellationToken = default)
        {
            return orders.Import(input, cancellationToken);
        }
    }

    public static async ValueTask Job(IOrders fakeOrders)
    {
        #region sample_jobs_testing_job

        ImportOrders job = new(fakeOrders);
        using JobExecutionContextImpl context = JobExecutionContextBuilder.For(job)
            .WithInput("webshop")
            .Build();

        await job.Execute(context, "webshop", context.CancellationToken);

        #endregion
    }

    public static async ValueTask Scheduler()
    {
        #region sample_jobs_testing_scheduler

        await using StandaloneSchedulerFactory factory = QuartzSchedulerBuilder
            .Create(q => q
                .UseInMemoryStore()
                .ConfigureScheduler(options =>
                    options.InstanceName = $"test-{Guid.NewGuid():N}"))
            .Build();

        IScheduler scheduler = await factory.GetScheduler();
        await scheduler.Start();

        #endregion
    }

    #region sample_jobs_testing_completion

    public sealed class CompletionListener : IJobListener
    {
        private readonly TaskCompletionSource<JobExecutionException?> completed =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<JobExecutionException?> Completed => completed.Task;

        public ValueTask JobWasExecuted(
            IJobExecutionContext context,
            JobExecutionException? jobException,
            CancellationToken cancellationToken = default)
        {
            completed.TrySetResult(jobException);
            return ValueTask.CompletedTask;
        }
    }

    #endregion

    public static async ValueTask Sqlite(string databasePath)
    {
        #region sample_jobs_testing_sqlite

        await using StandaloneSchedulerFactory factory = QuartzSchedulerBuilder
            .Create(q => q
                .ConfigureScheduler(options =>
                    options.InstanceName = $"test-{Guid.NewGuid():N}")
                .UsePersistentStore(store =>
                {
                    store.UseSqlite($"Data Source={databasePath}");
                    store.ProvisionSchema();
                }))
            .Build();

        #endregion
    }

    public static void LastAttempt(IOutbox outbox)
    {
        #region sample_testing_last_attempt

        DeliveryJob job = new(outbox);
        using JobExecutionContextImpl context = JobExecutionContextBuilder.For(job)
            .WithRetryAttempt(3)
            .Build();

        Func<Task> deliver = async () => await job.Execute(context, context.CancellationToken);

        #endregion
    }
}

/// <summary>Where <see cref="DeliveryJob" /> sends from, which a test fakes.</summary>
public interface IOutbox
{
    ValueTask Deliver(CancellationToken cancellationToken);

    ValueTask DeadLetter(CancellationToken cancellationToken);
}

#region sample_testing_delivery_job

[RetryPolicy(3, "00:05:00")]
public sealed class DeliveryJob(IOutbox outbox) : IJob
{
    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await outbox.Deliver(cancellationToken);
        }
        catch (HttpRequestException) when (IsLastAttempt(context))
        {
            await outbox.DeadLetter(cancellationToken);
            throw;
        }
    }

    // No retry follows the last attempt: the policy's attempts are spent, or there is no policy.
    private static bool IsLastAttempt(IJobExecutionContext context)
        => context.RetryPolicy is not { } policy || context.RetryAttempt >= policy.MaxAttempts;
}

#endregion
