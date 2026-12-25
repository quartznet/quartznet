using Microsoft.Extensions.Hosting;

namespace Quartz.Documentation.Samples.Configuration;

/// <summary>
/// Samples for docs/_content/docs/4.x/configuration/time-provider.md.
/// </summary>
public static class TimeProviderSamples
{
    public static void Register(IHostApplicationBuilder builder, TimeProvider clock)
    {
        #region sample_configuration_time_provider_register

        builder.AddQuartz(q => q.UseTimeProvider(clock));

        #endregion
    }

    public static void ATriggerYouBuild(TimeProvider clock)
    {
        #region sample_configuration_time_provider_trigger

        ITrigger trigger = TriggerBuilder.Create(clock)
            .WithIdentity("send-digest-hourly")
            .ForJob("send-digest")
            .WithSimpleSchedule(schedule => schedule
                .WithInterval(TimeSpan.FromHours(1))
                .RepeatForever())
            .Build();

        #endregion
    }

    public static void ADate(TimeProvider clock)
    {
        #region sample_configuration_time_provider_date

        DateTimeOffset start = DateBuilder.Create(clock)
            .InMonthOnDay(3, 15)
            .AtHourOfDay(9)
            .Build();

        #endregion
    }

    #region sample_configuration_time_provider_job

    public sealed class ExpireOrders(TimeProvider clock, IOrders orders) : IJob
    {
        public ValueTask Execute(
            IJobExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            DateTimeOffset limit = clock.GetUtcNow().AddDays(-30);
            return orders.ExpireBefore(limit, cancellationToken);
        }
    }

    #endregion

    public interface IOrders
    {
        ValueTask ExpireBefore(DateTimeOffset limit, CancellationToken cancellationToken);
    }
}
