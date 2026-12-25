using Microsoft.Extensions.Hosting;

namespace Quartz.Documentation.Samples.Operations;

/// <summary>
/// Samples for docs/_content/docs/4.x/operations/clustering.md.
/// </summary>
public static class ClusteringSamples
{
    public static void SmallestCluster(IHostApplicationBuilder builder, string connectionString)
    {
        #region sample_operations_clustering_smallest

        // Program.cs
        builder.AddQuartz(q =>
        {
            // the same name on every node makes them one cluster
            q.ConfigureScheduler(options => options.InstanceName = "orders");

            q.UsePersistentStore(store =>
            {
                store.UseSqlServer(connectionString);
                store.ConfigureStore(options => options.StoreJobDataAsStrings = true);
                store.UseClustering();
                store.UseExecutionHistory();
            });

            q.AddDeclaredJobs();
        });

        builder.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);

        #endregion
    }

    public static async Task WhatEachNodeIsRunning(IScheduler scheduler)
    {
        #region sample_operations_clustering_nodes

        List<ClusterNode> nodes = await scheduler.QueryClusterNodes();
        PagedResult<FireInstance> running =
            await scheduler.QueryFireInstances(new FireInstanceQuery());

        foreach (ClusterNode node in nodes)
        {
            int jobs = running.Items.Count(x => x.SchedulerInstanceId == node.InstanceId);
            Console.WriteLine($"{node.InstanceId}: {node.State}, runs {jobs} job(s)");
        }

        #endregion
    }
}
