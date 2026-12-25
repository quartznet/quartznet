using Microsoft.Extensions.Hosting;

namespace Quartz.Documentation.Samples.Triggers;

/// <summary>
/// Samples for docs/_content/docs/4.x/triggers/cron.md.
/// </summary>
public static class CronSamples
{
    public static void Fluent(IHostApplicationBuilder builder)
    {
        #region sample_triggers_cron_fluent

        // Program.cs
        builder.AddQuartz(q => q.ScheduleJob<RunPayroll>(trigger => trigger
            .WithIdentity("run-payroll")
            .WithCronSchedule("0 0 6 L * ?", schedule => schedule
                .InTimeZone(TimeZones.FindById("Europe/Helsinki")))));

        #endregion
    }

    public static void Lambda(IHostApplicationBuilder builder)
    {
        #region sample_triggers_cron_lambda

        // Program.cs
        builder.AddQuartz(q => q.ScheduleJob(
            "run-payroll",
            static (IPayroll payroll, CancellationToken cancellationToken) =>
                payroll.Run(cancellationToken),
            trigger => trigger.WithCronSchedule("0 0 6 L * ?", schedule => schedule
                .InTimeZone(TimeZones.FindById("Europe/Helsinki")))));

        #endregion
    }

    public static void Builder(IHostApplicationBuilder builder, TimeOnly time)
    {
        #region sample_triggers_cron_builder

        builder.AddQuartz(q => q.ScheduleJob<SendDigest>(trigger => trigger
            .WithIdentity("send-digest")
            .WithCronSchedule(cron => cron.AtTime(time).OnWeekdays())));

        #endregion
    }

    public static void Hash(IHostApplicationBuilder builder, IReadOnlyList<string> tenants)
    {
        #region sample_triggers_cron_hash

        builder.AddQuartz(q =>
        {
            q.AddJob<CleanUp>(job => job.WithIdentity("clean-up").StoreDurably());

            foreach (string tenant in tenants)
            {
                q.AddTrigger<CleanUp>(trigger => trigger
                    .ForJob("clean-up")
                    .WithIdentity($"clean-up-{tenant}")
                    .UsingJobData("tenant", tenant)
                    .WithCronSchedule("0 H H(0-5) * * ?")); // once a night
            }
        });

        #endregion
    }

    /// <summary>The attribute form, nested so that its name does not meet the fluent job's.</summary>
    public static class Declared
    {
        #region sample_triggers_cron_attributes

        // RunPayroll.cs
        [QuartzJob(Name = "run-payroll")]
        [CronTrigger("0 0 6 L * ?", TimeZone = "Europe/Helsinki")]
        public sealed class RunPayroll(IPayroll payroll) : IJob
        {
            public ValueTask Execute(
                IJobExecutionContext context,
                CancellationToken cancellationToken = default)
            {
                return payroll.Run(cancellationToken);
            }
        }

        #endregion
    }
}

public interface IPayroll
{
    ValueTask Run(CancellationToken cancellationToken = default);
}
