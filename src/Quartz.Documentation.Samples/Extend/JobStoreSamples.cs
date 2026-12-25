using System.Diagnostics;
using System.Diagnostics.Metrics;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using Quartz.Extensibility;
using Quartz.Impl;

namespace Quartz.Documentation.Samples.Extend;

/// <summary>
/// Samples for docs/_content/docs/4.x/extend/job-store.md.
/// </summary>
public static class JobStoreSamples
{
    #region sample_extend_job_store_decorator

    public sealed class MeteredJobStore(IJobStore inner, IMeterFactory meters)
        : DelegatingJobStore(inner)
    {
        private readonly Histogram<double> duration = meters
            .Create("MyApp.Quartz")
            .CreateHistogram<double>("myapp.quartz.acquire.duration", "s");

        public override async ValueTask<TriggerAcquisitionResult> AcquireNextTriggersAndFireDue(
            TriggerAcquisitionRequest request,
            CancellationToken cancellationToken = default)
        {
            long start = Stopwatch.GetTimestamp();
            try
            {
                return await InnerJobStore.AcquireNextTriggersAndFireDue(
                    request, cancellationToken);
            }
            finally
            {
                duration.Record(Stopwatch.GetElapsedTime(start).TotalSeconds);
            }
        }
    }

    #endregion

    public static void RegisterDecorator(IHostApplicationBuilder builder)
    {
        #region sample_extend_job_store_register_decorator

        // Program.cs
        builder.AddQuartz(q => q.UseJobStore(services => new MeteredJobStore(
            ActivatorUtilities.CreateInstance<RAMJobStore>(services),
            services.GetRequiredService<IMeterFactory>())));

        #endregion
    }

    public static void RegisterStore(IHostApplicationBuilder builder)
    {
        #region sample_extend_job_store_register

        // Program.cs
        builder.AddQuartz(q => q.UseJobStore<DocumentJobStore, DocumentStoreOptions>(
            options => options.Collection = "schedules"));

        #endregion
    }

    #region sample_extend_job_store_exclude

    public sealed class MaintenanceJobStore(IJobStore inner, IMaintenanceWindow window)
        : DelegatingJobStore(inner)
    {
        // "Namespace.TypeName, AssemblyName", as the store keeps it
        private static readonly string reports = new JobType(typeof(ReportingJob)).FullName;

        public override ValueTask<TriggerAcquisitionResult> AcquireNextTriggersAndFireDue(
            TriggerAcquisitionRequest request,
            CancellationToken cancellationToken = default)
        {
            if (window.IsOpen)
            {
                request = request with
                {
                    ExcludedJobTypeNames = [.. request.ExcludedJobTypeNames ?? [], reports]
                };
            }

            return InnerJobStore.AcquireNextTriggersAndFireDue(request, cancellationToken);
        }
    }

    #endregion

    public static TriggerState Resolve(StoredTriggerState stored, bool isExecuting)
    {
        #region sample_extend_job_store_state

        TriggerState state = TriggerStateResolver.Resolve(stored, isExecuting);

        #endregion

        return state;
    }

    public sealed class DocumentStoreOptions
    {
        public string Collection { get; set; } = "quartz";
    }

    /// <summary>
    /// Stands for the reader's store. A decorator, so that the registration compiles without a store.
    /// </summary>
    public sealed class DocumentJobStore(RAMJobStore inner) : DelegatingJobStore(inner);
}
