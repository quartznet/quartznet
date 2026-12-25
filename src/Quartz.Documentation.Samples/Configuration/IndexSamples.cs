using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Quartz.Documentation.Samples.Configuration;

/// <summary>
/// Samples for docs/_content/docs/4.x/configuration/index.md.
/// </summary>
public static class IndexSamples
{
    public static void Program(string[] args, string connectionString)
    {
        #region sample_configuration_index_program

        // Program.cs
        HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);

        builder.AddQuartz(q =>
        {
            q.ConfigureScheduler(options => options.InstanceName = "Digest");
            q.UseDefaultThreadPool(maxConcurrency: 20);

            q.UsePersistentStore(store =>
            {
                store.UseSqlServer(connectionString);
                store.ConfigureStore(options => options.StoreJobDataAsStrings = true);
                store.UseClustering();
                store.UseExecutionHistory();
            });

            q.ScheduleJob<SendDigest>(trigger => trigger
                .WithIdentity("send-digest")
                .WithCronSchedule("0 0 7 ? * MON-FRI"));
        });

        builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

        builder.Build().Run();

        #endregion
    }

    public static void ReadingYourOwnOptions(IHostApplicationBuilder builder)
    {
        #region sample_configuration_index_from_services

        builder.Services.AddOptions<DigestOptions>()
            .BindConfiguration("Digest")
            .ValidateOnStart();

        builder.AddQuartz(q => q.ScheduleJob<SendDigest>((services, trigger) =>
        {
            DigestOptions digest = services
                .GetRequiredService<IOptions<DigestOptions>>().Value;

            trigger
                .WithIdentity("send-digest")
                .WithCronSchedule(digest.Cron);
        }));

        #endregion
    }

    public static void AnOptionFromAService(IHostApplicationBuilder builder)
    {
        #region sample_configuration_index_options_from_service

        builder.Services.AddOptions<AdoJobStoreOptions>()
            .Configure<ITablePrefixSource>((options, source) =>
                options.TablePrefix = source.TablePrefix);

        #endregion
    }

    public static void Validation(IHostApplicationBuilder builder)
    {
        #region sample_configuration_index_job_scope

        builder.AddQuartz(q => q.ConfigureJobScope((scope, bundle, scheduler) =>
            scope.ServiceProvider.GetRequiredService<CurrentTenant>().Name =
                bundle.JobDetail.Key.Group));

        #endregion
    }

    public sealed class SendDigest(IEmailSender email) : IJob
    {
        public ValueTask Execute(
            IJobExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            return email.SendDigest(cancellationToken);
        }
    }

    public sealed class DigestOptions
    {
        public string Cron { get; set; } = "0 0 7 ? * MON-FRI";
    }

    public sealed class CurrentTenant
    {
        public string Name { get; set; } = "";
    }
}
