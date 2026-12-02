#region License
/*
 * All content copyright Marko Lahma, unless otherwise indicated. All rights reserved.
 *
 * Licensed under the Apache License, Version 2.0 (the "License"); you may not
 * use this file except in compliance with the License. You may obtain a copy
 * of the License at
 *
 *   http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS, WITHOUT
 * WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied. See the
 * License for the specific language governing permissions and limitations
 * under the License.
 *
 */
#endregion

using System.Text.Json;

using Microsoft.Extensions.DependencyInjection;

using ModelContextProtocol.Client;

using Quartz.Extensibility;
using Quartz.Tests.AspNetCore.Support;

namespace Quartz.Tests.AspNetCore.Mcp;

/// <summary>
/// <c>list_jobs_needing_attention</c>: the answer <c>GetJobHealth</c> gives, carried as a read tool (#4502).
/// </summary>
public sealed class McpJobsNeedingAttentionTest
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

    [Test]
    public async Task AViewerIsToldWhichJobsNeedAttentionAndWhy()
    {
        host = await McpTestHost.Start(services: services => services.AddQuartzExecutionHistory());
        (JobKey job, TriggerKey _) = await host.ScheduleJob();

        IExecutionHistoryStore history = host.Services.GetRequiredService<IExecutionHistoryStore>();
        DateTimeOffset firedAt = DateTimeOffset.UtcNow.AddMinutes(-5);
        for (int i = 0; i < 2; i++)
        {
            await history.AddExecution(new ExecutionHistoryEntry(
                host.Scheduler.SchedulerName, host.Scheduler.SchedulerInstanceId, job.Group, job.Name, job.Group, job.Name,
                firedAt.AddSeconds(i), TimeSpan.FromSeconds(1), Succeeded: false, ExceptionMessage: "the ledger did not balance")
            {
                Result = JobRunResult.Failed
            });
        }

        McpClient viewer = await host.Connect(RoleAuthenticationExtensions.Viewer);
        JsonElement answer = McpTestHost.Answer(await McpTestHost.Call(viewer, "list_jobs_needing_attention", new { scheduler = host.Scheduler.SchedulerName }));

        answer.GetProperty("hasMore").GetBoolean().Should().BeFalse();
        JsonElement row = answer.GetProperty("jobs").EnumerateArray().Should().ContainSingle().Subject;
        row.GetProperty("group").GetString().Should().Be(job.Group);
        row.GetProperty("name").GetString().Should().Be(job.Name);
        row.GetProperty("status").GetString().Should().Be("Degraded", "statuses travel as their names");

        JsonElement reason = row.GetProperty("reasons").EnumerateArray().Should().ContainSingle().Subject;
        reason.GetProperty("kind").GetString().Should().Be("Failing");
        reason.GetProperty("consecutiveFailures").GetInt32().Should().Be(2);
        reason.GetProperty("lastFailureMessage").GetString().Should().Be("the ledger did not balance");
        reason.TryGetProperty("triggerName", out _).Should().BeFalse("the members of the other kinds are left out");
    }
}
