using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Quartz.Documentation.Samples.Operations;

/// <summary>
/// Samples for docs/_content/docs/4.x/operations/leader-election.md.
/// </summary>
public static class LeaderElectionSamples
{
    public static void Register(IHostApplicationBuilder builder, string connectionString)
    {
        #region sample_operations_leader_election_register

        // Program.cs
        builder.AddQuartz(q =>
        {
            q.ConfigureScheduler(options => options.InstanceName = "orders");

            // no UseClustering(), and no InstanceId
            q.UsePersistentStore(store => store.UseSqlServer(connectionString));
            q.AddDeclaredJobs();
        });

        builder.AddQuartzHostedService(options =>
        {
            options.AutoStart = false; // the leader starts it
            options.WaitForJobsToComplete = true;
        });

        builder.Services.AddSingleton<SchedulerLeadership>();

        #endregion
    }

    #region sample_operations_leader_election_callbacks

    // SchedulerLeadership.cs
    public sealed class SchedulerLeadership(IScheduler scheduler)
    {
        public ValueTask OnStartedLeading(CancellationToken cancellationToken)
        {
            return scheduler.Start(cancellationToken);
        }

        public ValueTask OnStoppedLeading(CancellationToken cancellationToken)
        {
            // Standby throws once the host has shut the scheduler down
            return scheduler.Status == SchedulerStatus.Running
                ? scheduler.Standby(cancellationToken)
                : ValueTask.CompletedTask;
        }
    }

    #endregion

    public static void IdleWait(IQuartzBuilder q)
    {
        #region sample_operations_leader_election_idle_wait

        q.ConfigureScheduler(options => options.IdleWaitTime = TimeSpan.FromSeconds(5));

        #endregion
    }
}
