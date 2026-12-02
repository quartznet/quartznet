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
using Microsoft.Extensions.Logging;

using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

using Quartz.Mcp.Impl;
using Quartz.Tests.AspNetCore.Support;

namespace Quartz.Tests.AspNetCore.Mcp;

/// <summary>
/// MCP hands every change a tool makes to the application's <see cref="IOperatorActionAuditor" />, in the request's
/// scope, after every role — and for a confirmed tool after its confirmation, never at the preview — and tells it how
/// the change ended (#4505).
/// </summary>
public sealed class McpAuditorTest
{
    private const string OperatorRequester = RoleAuthenticationExtensions.Operator + "-user via MCP";

    private McpTestHost? host;
    private RecordingAuditor auditor = null!;
    private JobKey job = null!;
    private TriggerKey trigger = null!;

    [SetUp]
    public void SetUp()
    {
        auditor = new RecordingAuditor();
    }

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
    /// Every tool that changes something asks the auditor once, as its route, and tells it once; the confirmed two
    /// on the confirmed call only. A read asks nothing.
    /// </summary>
    [Test]
    public async Task EveryChangeToolIsAuthorizedAndRecordedOnce()
    {
        McpClient admin = await Start(RoleAuthenticationExtensions.Administrator);

        Dictionary<string, Func<Task>> calls = new(StringComparer.Ordinal)
        {
            ["pause_trigger"] = () => Call(admin, "pause_trigger", TriggerArguments(reason: "maintenance")),
            ["pause_job"] = () => Call(admin, "pause_job", JobArguments(reason: "maintenance")),
            ["resume_trigger"] = () => Call(admin, "resume_trigger", TriggerArguments()),
            ["resume_job"] = () => Call(admin, "resume_job", JobArguments()),
            ["trigger_job"] = () => Call(admin, "trigger_job", JobArguments()),
            ["interrupt"] = () => Call(admin, "interrupt", new Dictionary<string, object?> { ["scheduler"] = host!.Scheduler.SchedulerName, ["fireInstanceId"] = "fire-1" }),
            ["reset_trigger_from_error"] = () => Call(admin, "reset_trigger_from_error", TriggerArguments()),
            ["reschedule"] = () => Confirmed(admin, "reschedule", TriggerArguments(cronExpression: "0 0 3 * * ?")),
            ["unschedule"] = () => Confirmed(admin, "unschedule", TriggerArguments()),
        };

        QuartzTools.Create().Where(static tool => tool.Changes).Select(static tool => tool.Name).Should().BeEquivalentTo(calls.Keys,
            "the sweep is every tool that changes something; a new one is added here");

        List<string> wrong = [];
        foreach ((string tool, Func<Task> call) in calls)
        {
            auditor.Clear();
            await call();

            string route = QuartzTools.Create().Single(candidate => candidate.Name == tool).Routes[0].Name;
            if (auditor.Asked.Count != 1 || auditor.Asked[0].Operation != route || auditor.Asked[0].Channel != OperatorChannel.Mcp)
            {
                wrong.Add($"{tool} asked {string.Join(", ", auditor.Asked.Select(action => action.Operation))}");
            }

            if (auditor.Recorded.Count != 1)
            {
                wrong.Add($"{tool} was recorded {auditor.Recorded.Count} times");
            }
        }

        wrong.Should().BeEmpty();

        auditor.Clear();
        await Call(admin, "get_job", JobArguments());
        auditor.Asked.Should().BeEmpty("a read never reaches an auditor");
    }

    /// <summary>
    /// A refused tool answers the reason as a role refusal does, and changes nothing. The auditor is asked with who
    /// called, through which client, and the requester and reason the pause would record.
    /// </summary>
    [Test]
    public async Task ARefusedToolAnswersTheReasonAndChangesNothing()
    {
        auditor.Decide = static _ => OperatorActionDecision.Refuse("change freeze until 18:00");
        McpClient client = await Start(RoleAuthenticationExtensions.Operator);

        JsonElement error = McpTestHost.Error(await McpTestHost.Call(client, "pause_trigger", TriggerArguments(reason: "maintenance")));

        error.GetProperty("code").GetString().Should().Be("forbidden");
        error.GetProperty("message").GetString().Should().Be($"Not authorized for PauseTrigger on scheduler {host!.Scheduler.SchedulerName}: change freeze until 18:00");
        (await host.Scheduler.GetTriggerState(trigger)).Should().Be(TriggerState.Normal);

        OperatorAction asked = auditor.Asked.Should().ContainSingle().Which;
        asked.Channel.Should().Be(OperatorChannel.Mcp);
        asked.Client.Should().Be("test-agent/1.0", "the client's name for itself, as it stated it");
        asked.Operation.Should().Be("PauseTrigger");
        asked.Triggers.Should().Equal(trigger);
        asked.RequestedBy.Should().Be(OperatorRequester);
        asked.Reason.Should().Be("maintenance");
        auditor.Recorded.Should().ContainSingle().Which.Outcome.Result.Should().Be(OperatorActionResult.Refused);
    }

    /// <summary>
    /// A confirmed tool is audited on the call that applies it, after its token holds: the preview changes nothing
    /// and asks nothing.
    /// </summary>
    [Test]
    public async Task AConfirmedChangeIsAuditedOnceAfterTheConfirmation()
    {
        McpClient admin = await Start(RoleAuthenticationExtensions.Administrator);

        JsonElement preview = McpTestHost.Answer(await McpTestHost.Call(admin, "reschedule", TriggerArguments(cronExpression: "0 0 3 * * ?")));
        auditor.Asked.Should().BeEmpty("a preview changes nothing");

        Dictionary<string, object?> confirmed = TriggerArguments(cronExpression: "0 0 3 * * ?");
        confirmed["confirmationToken"] = preview.GetProperty("confirmationToken").GetString();
        McpTestHost.Answer(await McpTestHost.Call(admin, "reschedule", confirmed)).GetProperty("applied").GetBoolean().Should().BeTrue();

        auditor.Asked.Should().ContainSingle().Which.Operation.Should().Be("RescheduleJob");
        (OperatorAction _, OperatorActionOutcome outcome) = auditor.Recorded.Should().ContainSingle().Which;
        outcome.Result.Should().Be(OperatorActionResult.Done);
        outcome.Message.Should().Contain("0 0 3 * * ?");
    }

    /// <summary>
    /// A change the caller's role does not allow is recorded as refused, as the Action Log enters it, and the
    /// auditor is not asked.
    /// </summary>
    [Test]
    public async Task ARoleRefusalIsRecordedAsRefused()
    {
        McpClient viewer = await Start(RoleAuthenticationExtensions.Viewer);

        McpTestHost.Error(await McpTestHost.Call(viewer, "resume_job", JobArguments())).GetProperty("code").GetString().Should().Be("forbidden");

        auditor.Asked.Should().BeEmpty();
        (OperatorAction action, OperatorActionOutcome outcome) = auditor.Recorded.Should().ContainSingle().Which;
        action.Operation.Should().Be("ResumeJob");
        action.Jobs.Should().Equal(job);
        outcome.Result.Should().Be(OperatorActionResult.Refused);
        outcome.Message.Should().EndWith("it needs Operate");
    }

    /// <summary>
    /// An auditor's <see cref="OperatorActionDecision.Allow(string?)" /> names who a run and a pause record in place of
    /// <c>&lt;user&gt; via MCP</c>.
    /// </summary>
    [Test]
    public async Task AnAuditorNamesTheRequesterOfARunAndAPause()
    {
        auditor.Decide = static _ => OperatorActionDecision.Allow("audit:7");
        McpClient client = await Start(RoleAuthenticationExtensions.Operator);

        McpTestHost.Answer(await McpTestHost.Call(client, "trigger_job", JobArguments()));
        McpTestHost.Answer(await McpTestHost.Call(client, "pause_trigger", TriggerArguments(reason: "maintenance")));

        List<ITrigger> ofJob = await host!.Scheduler.GetTriggersOfJob(job);
        ofJob.Where(candidate => !candidate.Key.Equals(trigger)).Should().ContainSingle()
            .Which.JobDataMap[SchedulerConstants.RequestedBy].Should().Be("audit:7");
        PauseInfo pause = (await host.Scheduler.GetTriggerPause(trigger))!;
        pause.RequestedBy.Should().Be("audit:7");
        pause.Reason.Should().Be("maintenance");

        auditor.Asked.Select(action => action.RequestedBy).Should().Equal(OperatorRequester, OperatorRequester);
        auditor.Recorded.Select(record => record.Action.RequestedBy).Should().Equal("audit:7", "audit:7");
    }

    /// <summary>
    /// An auditor that throws while deciding refuses the call, logged as <c>9505</c>; one that throws while recording
    /// leaves the answer, logged as <c>9506</c>.
    /// </summary>
    [Test]
    public async Task AnAuditorThatThrowsRefusesWhileDecidingAndIsLoggedWhileRecording()
    {
        auditor.AuthorizeThrows = new InvalidOperationException("the audit database is down");
        McpClient client = await Start(RoleAuthenticationExtensions.Operator);

        JsonElement error = McpTestHost.Error(await McpTestHost.Call(client, "resume_job", JobArguments()));
        error.GetProperty("message").GetString().Should().EndWith(": the audit could not be written");
        host!.Logs.WithEventId(9505).Should().ContainSingle().Which.Level.Should().Be(LogLevel.Error);

        auditor.AuthorizeThrows = null;
        auditor.RecordThrows = new InvalidOperationException("the audit database is down");

        JsonElement answer = McpTestHost.Answer(await McpTestHost.Call(client, "pause_job", JobArguments(reason: "maintenance")));
        answer.GetProperty("applied").GetBoolean().Should().BeTrue();
        host.Logs.WithEventId(9506).Should().ContainSingle().Which.Message.Should().Contain("PauseJob").And.Contain("Done");
    }

    private async Task<McpClient> Start(string role)
    {
        host = await McpTestHost.Start(services: services => services.AddSingleton<IOperatorActionAuditor>(auditor));
        (job, trigger) = await host.ScheduleJob();
        return await host.Connect(role);
    }

    private static async Task Call(McpClient client, string tool, Dictionary<string, object?> arguments)
    {
        McpTestHost.Answer(await McpTestHost.Call(client, tool, arguments));
    }

    /// <summary>A confirmed tool's preview, then its confirmation with the token the preview answered.</summary>
    private static async Task Confirmed(McpClient client, string tool, Dictionary<string, object?> arguments)
    {
        JsonElement preview = McpTestHost.Answer(await McpTestHost.Call(client, tool, arguments));
        arguments["confirmationToken"] = preview.GetProperty("confirmationToken").GetString();
        McpTestHost.Answer(await McpTestHost.Call(client, tool, arguments));
    }

    private Dictionary<string, object?> JobArguments(string? reason = null)
    {
        Dictionary<string, object?> arguments = new() { ["scheduler"] = host!.Scheduler.SchedulerName, ["group"] = job.Group, ["name"] = job.Name };
        if (reason is not null)
        {
            arguments["reason"] = reason;
        }

        return arguments;
    }

    private Dictionary<string, object?> TriggerArguments(string? reason = null, string? cronExpression = null)
    {
        Dictionary<string, object?> arguments = new() { ["scheduler"] = host!.Scheduler.SchedulerName, ["group"] = trigger.Group, ["name"] = trigger.Name };
        if (reason is not null)
        {
            arguments["reason"] = reason;
        }

        if (cronExpression is not null)
        {
            arguments["cronExpression"] = cronExpression;
        }

        return arguments;
    }
}
