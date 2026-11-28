using System.Text.Json;

using Microsoft.Extensions.DependencyInjection;

using ModelContextProtocol.Client;

using Quartz.Extensibility;
using Quartz.Tests.AspNetCore.Support;

namespace Quartz.Tests.AspNetCore.Mcp;

/// <summary>
/// <c>query_history</c> carries the filters it offers to the history store, as every other carrier of a history
/// read does.
/// </summary>
public sealed class McpQueryHistoryTest
{
    private McpTestHost? host;

    [TearDown]
    public async Task TearDown()
    {
        if (host is not null)
        {
            await host.DisposeAsync();
            host = null;
        }
    }

    /// <summary>
    /// A backfill runs each slot under a trigger of its own, so the trigger filter alone never lists it;
    /// <c>includeBackfills</c> reaches the store and does.
    /// </summary>
    [Test]
    public async Task ATriggersBackfillsAreListedWhenTheToolIsAskedForThem()
    {
        host = await McpTestHost.Start(services: services => services.AddQuartzExecutionHistory());
        (JobKey job, TriggerKey trigger) = await host.ScheduleJob();

        IExecutionHistoryStore history = host.Services.GetRequiredService<IExecutionHistoryStore>();
        DateTimeOffset firedAt = DateTimeOffset.UtcNow.AddMinutes(-5);
        await history.AddExecution(Run(job, trigger.Group, trigger.Name, firedAt, "own"));
        await history.AddExecution(Run(job, SchedulerConstants.BackfillGroupPrefix + trigger.Group, trigger.Name + "@2026-09-01T00:00:00Z", firedAt.AddMinutes(1), "slot"));

        McpClient viewer = await host.Connect(RoleAuthenticationExtensions.Viewer);
        string scheduler = host.Scheduler.SchedulerName;
        object key = new { group = trigger.Group, name = trigger.Name };

        (await EntryIds(viewer, new { scheduler, trigger = key })).Should().Equal(["own"],
            "the trigger is matched exactly unless the tool is asked for its backfills");
        (await EntryIds(viewer, new { scheduler, trigger = key, includeBackfills = true })).Should().Equal(["slot", "own"],
            "the tool forwards includeBackfills, so the slot backfilled for the trigger is listed with it");
    }

    private static async Task<List<string?>> EntryIds(McpClient client, object arguments)
    {
        JsonElement answer = McpTestHost.Answer(await McpTestHost.Call(client, "query_history", arguments));
        return [.. answer.GetProperty("executions").EnumerateArray().Select(static row => row.GetProperty("entryId").GetString())];
    }

    private ExecutionHistoryEntry Run(JobKey job, string triggerGroup, string triggerName, DateTimeOffset firedAt, string entryId) =>
        new(host!.Scheduler.SchedulerName, host.Scheduler.SchedulerInstanceId, job.Group, job.Name, triggerGroup, triggerName,
            firedAt, TimeSpan.FromSeconds(1), Succeeded: true, ExceptionMessage: null)
        {
            EntryId = entryId,
            Result = JobRunResult.Succeeded
        };
}
