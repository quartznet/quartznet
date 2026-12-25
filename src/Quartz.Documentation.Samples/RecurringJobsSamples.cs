using Microsoft.Extensions.Hosting;

namespace Quartz.Documentation.Samples;

/// <summary>
/// Samples for docs/_content/index.md and docs/_content/docs/4.x/jobs/recurring.md: one job, declared in
/// the three ways there are.
/// </summary>
public static class RecurringJobsSamples
{
    public static void Attributes(IHostApplicationBuilder builder)
    {
        #region sample_recurring_attributes

        // Program.cs
        builder.AddQuartz(q => q.AddDeclaredJobs());

        #endregion
    }

    public static void Fluent(IHostApplicationBuilder builder)
    {
        #region sample_recurring_fluent

        // Program.cs
        builder.AddQuartz(q => q.ScheduleJob<SendDigest>(trigger => trigger
            .WithIdentity("send-digest")
            .WithCronSchedule("0 0 7 ? * MON-FRI")));

        #endregion
    }

    public static void Lambda(IHostApplicationBuilder builder)
    {
        #region sample_recurring_lambda

        // Program.cs
        builder.AddQuartz(q => q.ScheduleJob(
            "send-digest",
            static (IEmailSender email, CancellationToken cancellationToken) =>
                email.SendDigest(cancellationToken),
            trigger => trigger.WithCronSchedule("0 0 7 ? * MON-FRI")));

        #endregion
    }

    #region sample_recurring_fluent_job

    // SendDigest.cs
    public sealed class SendDigest(IEmailSender email) : IJob
    {
        public ValueTask Execute(
            IJobExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            return email.SendDigest(cancellationToken);
        }
    }

    #endregion

    public static class Declared
    {
        public static void Mixed(IHostApplicationBuilder builder)
        {
            #region sample_recurring_mixed

            builder.AddQuartz(q =>
            {
                q.AddDeclaredJobs();

                // SendDigest runs on its own schedule, and once more when the application starts
                q.AddTrigger<SendDigest>(trigger => trigger
                    .ForJob("send-digest")
                    .WithIdentity("send-digest-at-start")
                    .StartNow());
            });

            #endregion
        }

        #region sample_recurring_attributes_job

        // SendDigest.cs
        [QuartzJob(Name = "send-digest")]
        [CronTrigger("0 0 7 ? * MON-FRI")]
        public sealed class SendDigest(IEmailSender email) : IJob
        {
            public ValueTask Execute(
                IJobExecutionContext context,
                CancellationToken cancellationToken = default)
            {
                return email.SendDigest(cancellationToken);
            }
        }

        #endregion
    }
}
