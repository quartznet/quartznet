using Microsoft.Extensions.Hosting;

namespace Quartz.Documentation.Samples.Operations;

/// <summary>
/// Samples for docs/_content/docs/4.x/operations/node-ids.md.
/// </summary>
public static class NodeIdsSamples
{
    public static void FromPodName(IHostApplicationBuilder builder, string connectionString)
    {
        #region sample_operations_node_ids_pod_name

        // Program.cs
        string? podName = builder.Configuration["POD_NAME"];

        builder.AddQuartz(q =>
        {
            q.ConfigureScheduler(options =>
            {
                options.InstanceName = "orders";

                if (!string.IsNullOrEmpty(podName))
                {
                    options.InstanceId = podName; // without it, the id is generated
                }
            });

            q.UsePersistentStore(store =>
            {
                store.UseSqlServer(connectionString);
                store.UseClustering();
            });
        });

        #endregion
    }
}
