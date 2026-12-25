using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Quartz.Documentation.Samples.Extend;

#region sample_extend_libraries_contribute

public static class OutboxServiceCollectionExtensions
{
    public static IServiceCollection AddAcmeOutbox(this IServiceCollection services)
    {
        // a second call must not add everything twice
        if (services.Any(service => service.ServiceType == typeof(OutboxMarker)))
        {
            return services;
        }

        services.AddSingleton<OutboxMarker>();

        return services.ConfigureAllQuartzSchedulers(q => q.ScheduleJob<DrainOutboxJob>(
            trigger => trigger
                .WithIdentity("drain", "acme.outbox")
                .WithSimpleSchedule(TimeSpan.FromSeconds(30)),
            job => job.WithIdentity("drain", "acme.outbox")));
    }

    private sealed class OutboxMarker;
}

#endregion

/// <summary>
/// Samples for docs/_content/docs/4.x/extend/libraries.md.
/// </summary>
public static class LibrariesSamples
{
    public static void AppRegistration(IHostApplicationBuilder builder)
    {
        #region sample_extend_libraries_app

        // Program.cs
        builder.AddQuartz();
        builder.AddQuartzHostedService();

        builder.Services.AddAcmeOutbox();

        #endregion
    }

    public static void OneScheduler(IServiceCollection services, string schedulerName)
    {
        #region sample_extend_libraries_one_scheduler

        services.ConfigureAllQuartzSchedulers(q =>
        {
            if (q.SchedulerName == schedulerName)
            {
                q.AddJobMiddleware<OutboxMiddleware>();
            }
        });

        #endregion
    }

    public static void Limit(IServiceCollection services)
    {
        #region sample_extend_libraries_limit

        services.ConfigureAllQuartzSchedulers(q => q.UseExecutionLimits(limits =>
            limits.ForGroup("acme.outbox", maxConcurrent: 4)));

        #endregion
    }

    #region sample_extend_libraries_own_scheduler

    public static IServiceCollection AddAcmeOutboxScheduler(
        this IServiceCollection services,
        Action<IQuartzBuilder> configureStore)
    {
        services.AddQuartz("acme.outbox", q =>
        {
            q.UseDefaultThreadPool(maxConcurrency: 4);
            q.AddQuartzHealthChecks();
            configureStore(q); // the app chooses the database
        });

        return services.AddQuartzHostedService("acme.outbox");
    }

    #endregion

    #region sample_extend_libraries_resolve

    public sealed class OutboxControl(
        [FromKeyedServices("acme.outbox")] IScheduler scheduler)
    {
        public ValueTask Pause(CancellationToken cancellationToken)
        {
            return scheduler.Standby(cancellationToken);
        }
    }

    #endregion

    public static void Options(
        IServiceCollection services,
        Action<AcmeOutboxOptions>? configure)
    {
        #region sample_extend_libraries_options

        services.AddQuartz("acme.outbox", q =>
            q.AddPlugin<AcmeOutboxPlugin, AcmeOutboxOptions>(options =>
            {
                options.DrainInterval = TimeSpan.FromSeconds(30);
                configure?.Invoke(options);
            }));

        #endregion
    }

    #region sample_extend_libraries_middleware

    public sealed class OutboxMiddleware(IOutboxContext outbox) : IJobExecutionMiddleware
    {
        public async ValueTask Invoke(
            IJobExecutionContext context,
            JobExecutionDelegate next,
            CancellationToken cancellationToken = default)
        {
            using (outbox.Begin(context.FireInstanceId))
            {
                await next(context, cancellationToken);
            }
        }
    }

    #endregion

    #region sample_extend_libraries_runs

    public sealed record SendReminder(string ConversationId, string MessageId, string Text);

    public sealed class Reminders(IScheduler scheduler)
    {
        public async ValueTask Schedule(
            SendReminder reminder,
            TimeSpan delay,
            CancellationToken cancellationToken)
        {
            OneOffJobOptions options = new()
            {
                Name = reminder.MessageId,        // this one run
                Group = reminder.ConversationId,  // what it belongs to
                Replace = true
            };

            await scheduler.ScheduleJob<SendReminderJob, SendReminder>(
                reminder, delay, options, cancellationToken);
        }

        public ValueTask<List<TriggerKey>> CancelConversation(
            string conversationId,
            CancellationToken cancellationToken)
        {
            return scheduler.UnscheduleJobs(
                GroupMatcher<TriggerKey>.GroupEquals(conversationId),
                cancellationToken);
        }
    }

    #endregion

    public sealed class SendReminderJob(IReminderSink sink) : IJob<SendReminder>
    {
        public ValueTask Execute(
            IJobExecutionContext context,
            SendReminder input,
            CancellationToken cancellationToken = default)
        {
            return sink.Send(input.ConversationId, input.Text, cancellationToken);
        }
    }

    public static void EnlistmentSource(IQuartzBuilder q, string connectionString)
    {
        #region sample_extend_libraries_enlistment_source

        q.UsePersistentStore(store =>
        {
            store.UseSqlServer(connectionString);
            store.ConfigureStore(options =>
            {
                options.AcceptEnlistedTransactions = true;
                options.EnlistmentSource = context =>
                {
                    if (UnitOfWork.Current is not { } unit)
                    {
                        return null; // no transaction: the store uses its own
                    }

                    IDisposable enlistment =
                        context.Scheduler.EnlistTransaction(unit.Transaction);

                    // ends the enlistment after the commit, not after this call
                    return unit.EndAfterCompletion(enlistment);
                };
            });
        });

        #endregion
    }
}
