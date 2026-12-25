using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Quartz.Documentation.Samples;

/// <summary>
/// Samples for docs/_content/docs/4.x/quick-start.md.
/// </summary>
/// <remarks>
/// Each <c>Program.cs</c> on that page is the body of a method here, because a class library cannot hold
/// top-level statements. The page says which <c>using</c> directive the files need.
/// </remarks>
public static class QuickStartSamples
{
    public static void Attributes(string[] args)
    {
        #region sample_quick_start_attributes

        // Program.cs
        HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);

        builder.AddQuartz(q => q.AddDeclaredJobs());
        builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

        builder.Build().Run();

        #endregion
    }

    public static void Fluent(string[] args)
    {
        #region sample_quick_start_fluent

        // Program.cs
        HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);

        builder.AddQuartz(q => q.ScheduleJob<SendDigest>(trigger => trigger
            .WithIdentity("send-digest")
            .WithCronSchedule("0/10 * * * * ?")));
        builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

        builder.Build().Run();

        #endregion
    }

    public static void Lambda(string[] args)
    {
        #region sample_quick_start_lambda

        // Program.cs
        HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);

        builder.AddQuartz(q => q.ScheduleJob(
            "send-digest",
            static (ILogger<Program> logger) => logger.LogInformation("Sending the digest"),
            trigger => trigger.WithCronSchedule("0/10 * * * * ?")));
        builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

        builder.Build().Run();

        #endregion
    }

    public static void InADatabase(IHostApplicationBuilder builder, string connectionString)
    {
        #region sample_quick_start_database

        builder.AddQuartz(q =>
        {
            q.UsePersistentStore(store =>
            {
                store.UseSqlServer(connectionString);
                store.ConfigureStore(options => options.StoreJobDataAsStrings = true);
                store.UseExecutionHistory();

                if (builder.Environment.IsDevelopment())
                {
                    store.ProvisionSchema(); // creates the tables that are missing
                }
            });

            q.AddDeclaredJobs();
        });

        #endregion
    }

    #region sample_quick_start_fluent_job

    // SendDigest.cs
    public sealed class SendDigest(ILogger<SendDigest> logger) : IJob
    {
        public ValueTask Execute(
            IJobExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            logger.LogInformation("Sending the digest");
            return ValueTask.CompletedTask;
        }
    }

    #endregion

    public static class Declared
    {
        #region sample_quick_start_attributes_job

        // SendDigest.cs
        [QuartzJob]
        [CronTrigger("0/10 * * * * ?")]
        public sealed class SendDigest(ILogger<SendDigest> logger) : IJob
        {
            public ValueTask Execute(
                IJobExecutionContext context,
                CancellationToken cancellationToken = default)
            {
                logger.LogInformation("Sending the digest");
                return ValueTask.CompletedTask;
            }
        }

        #endregion
    }

    /// <summary>Stands in for the class the compiler makes of a <c>Program.cs</c>.</summary>
    public sealed class Program;
}

#region sample_quick_start_run_once

public sealed class SignUp(IScheduler scheduler)
{
    public async ValueTask Complete(string email, CancellationToken cancellationToken)
    {
        await scheduler.ScheduleJob<SendWelcomeEmail, string>(
            email,
            TimeSpan.FromMinutes(5),
            cancellationToken: cancellationToken);
    }
}

#endregion

#region sample_quick_start_typed_job

public sealed class SendWelcomeEmail(ILogger<SendWelcomeEmail> logger) : IJob<string>
{
    public ValueTask Execute(
        IJobExecutionContext context,
        string email,
        CancellationToken cancellationToken = default)
    {
        logger.LogInformation("Welcome, {Email}", email);
        return ValueTask.CompletedTask;
    }
}

#endregion

public sealed class HelloJob : IJob
{
    public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default) => default;
}
