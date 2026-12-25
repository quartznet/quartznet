using Microsoft.Extensions.Hosting;

namespace Quartz.Documentation.Samples.JobPages;

/// <summary>
/// Samples for docs/_content/docs/4.x/jobs/data.md.
/// </summary>
public static class DataSamples
{
    public interface IReports
    {
        ValueTask Send(string region, int days, CancellationToken cancellationToken);
    }

    public interface IOrderFeed
    {
        ValueTask<DateTimeOffset> CopySince(DateTimeOffset? since, CancellationToken cancellationToken);
    }

    #region sample_jobs_data_typed_job

    public sealed record ReportRequest(string Region, int Days);

    public sealed class SendReport(IReports reports) : IJob<ReportRequest>
    {
        public ValueTask Execute(
            IJobExecutionContext context,
            ReportRequest input,
            CancellationToken cancellationToken = default)
        {
            return reports.Send(input.Region, input.Days, cancellationToken);
        }
    }

    #endregion

    public static void TypedInput(IHostApplicationBuilder builder)
    {
        #region sample_jobs_data_typed_schedule

        builder.AddQuartz(q =>
        {
            q.AddJob<SendReport>(job => job
                .WithIdentity("send-report")
                .StoreDurably());

            q.AddTrigger<SendReport>(trigger => trigger
                .ForJob("send-report")
                .WithIdentity("send-report-emea")
                .UsingInput(new ReportRequest("emea", 7))
                .WithCronSchedule("0 0 7 ? * MON"));

            q.AddTrigger<SendReport>(trigger => trigger
                .ForJob("send-report")
                .WithIdentity("send-report-apac")
                .UsingInput(new ReportRequest("apac", 30))
                .WithCronSchedule("0 0 7 1 * ?"));
        });

        #endregion
    }

    #region sample_jobs_data_map_job

    public sealed class ExportOrders(IReports reports) : IJob
    {
        public ValueTask Execute(
            IJobExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            JobDataMap data = context.MergedJobDataMap;
            string region = data.GetString("region") ?? "emea";
            int days = data.GetInt("days");

            return reports.Send(region, days, cancellationToken);
        }
    }

    #endregion

    public static void MapOnJobAndTrigger(IHostApplicationBuilder builder)
    {
        #region sample_jobs_data_map_schedule

        builder.AddQuartz(q =>
        {
            q.AddJob<ExportOrders>(job => job
                .WithIdentity("export-orders")
                .UsingJobData("days", "7"));

            q.AddTrigger<ExportOrders>(trigger => trigger
                .ForJob("export-orders")
                .WithIdentity("export-orders-apac")
                .UsingJobData("region", "apac")
                .UsingJobData("days", "30") // wins over the job's 7
                .WithCronSchedule("0 0 2 * * ?"));
        });

        #endregion
    }

    public static void Strings(JobDataMap data, Guid batchId)
    {
        #region sample_jobs_data_put_as_string

        data.PutAsString("batchId", batchId);
        data.PutAsString("window", TimeSpan.FromHours(6));

        Guid batch = data.Get<Guid>("batchId");
        TimeSpan window = data.Get<TimeSpan>("window");

        #endregion
    }

    public static class Properties
    {
        #region sample_jobs_data_properties

        public sealed class ExportOrders(IReports reports) : IJob
        {
            public string Region { get; set; } = "emea";

            public int Days { get; set; } = 7;

            public ValueTask Execute(
                IJobExecutionContext context,
                CancellationToken cancellationToken = default)
            {
                return reports.Send(Region, Days, cancellationToken);
            }
        }

        #endregion

        public static void Schedule(IHostApplicationBuilder builder)
        {
            #region sample_jobs_data_properties_schedule

            builder.AddQuartz(q => q.ScheduleJob<ExportOrders>(trigger => trigger
                .WithIdentity("export-orders-apac")
                .UsingJobData(job => job.Region, "apac")
                .WithCronSchedule("0 0 2 * * ?")));

            #endregion
        }
    }

    #region sample_jobs_data_persist

    [PersistJobDataAfterExecution]
    [DisallowConcurrentExecution]
    public sealed class CopyOrders(IOrderFeed feed) : IJob
    {
        public async ValueTask Execute(
            IJobExecutionContext context,
            CancellationToken cancellationToken = default)
        {
            JobDataMap data = context.JobDetail.JobDataMap;
            DateTimeOffset? since = data.TryGetDateTimeOffset("copiedUntil", out DateTimeOffset last)
                ? last
                : null;

            DateTimeOffset until = await feed.CopySince(since, cancellationToken);
            data.PutAsString("copiedUntil", until);
        }
    }

    #endregion

    public static void AsStrings(IHostApplicationBuilder builder, string connectionString)
    {
        #region sample_jobs_data_store_as_strings

        builder.AddQuartz(q => q.UsePersistentStore(store =>
        {
            store.UseSqlServer(connectionString);
            store.ConfigureStore(options => options.StoreJobDataAsStrings = true);
        }));

        #endregion
    }
}
