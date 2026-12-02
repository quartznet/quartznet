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

using System.Net;
using System.Text;
using System.Text.Json;

using FakeItEasy;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using Quartz.AspNetCore;
using Quartz.Extensibility;
using Quartz.Tests.AspNetCore.Dashboard;
using Quartz.Tests.AspNetCore.Support;

namespace Quartz.Tests.AspNetCore.HttpApi;

/// <summary>
/// The HTTP API hands every change a request makes to the application's <see cref="IOperatorActionAuditor" />,
/// in the request's scope, after every role and before the scheduler is looked up, and tells it how the request
/// ended once it has been answered (#4505).
/// </summary>
/// <remarks>
/// A live host over the test application. The scheduler is a fake where what is under test is whether a call
/// reached it and what it answered, and a real one, never started, where it is what the scheduler stored.
/// </remarks>
[NonParallelizable]
public sealed class OperatorActionAuditorHttpApiTest
{
    private const string Operator = RoleAuthenticationExtensions.Operator;
    private const string OperatorUser = Operator + "-user";

    private static readonly JobKey jobKey = new("export", "reports");
    private static readonly TriggerKey triggerKey = new("hourly", "reports");

    private readonly List<WebApplicationFactory<Program>> factories = [];
    private readonly List<IScheduler> schedulers = [];
    private readonly RecordingLoggerProvider logs = new();
    private RecordingAuditor auditor = null!;

    [SetUp]
    public void SetUp()
    {
        auditor = new RecordingAuditor();
        logs.Clear();
    }

    [TearDown]
    public async Task TearDown()
    {
        foreach (IScheduler scheduler in schedulers)
        {
            await scheduler.Shutdown();
        }

        foreach (WebApplicationFactory<Program> factory in factories)
        {
            await factory.DisposeAsync();
        }

        schedulers.Clear();
        factories.Clear();
    }

    /// <summary>
    /// A refusal is the <c>403</c> a role refusal is, with the auditor's reason where the role would be, and nothing
    /// reaches the scheduler. The auditor is told of its own refusal, and the application's log says it as
    /// <c>9015</c>.
    /// </summary>
    [Test]
    public async Task ARefusalIsA403WithTheReasonAndReachesNoScheduler()
    {
        auditor.Decide = static _ => OperatorActionDecision.Refuse("change freeze until 18:00");
        Api api = StartWithFake();

        using HttpResponseMessage response = await api.Post($"triggers/{triggerKey.Group}/{triggerKey.Name}/pause", body: null);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Detail(response)).Should().Be($"Not authorized for PauseTrigger on scheduler {TestData.SchedulerName}: change freeze until 18:00");
        api.ReachedTheScheduler().Should().BeNull();

        OperatorAction asked = auditor.Asked.Should().ContainSingle().Which;
        asked.Channel.Should().Be(OperatorChannel.HttpApi);
        asked.Operation.Should().Be("PauseTrigger");
        asked.Access.Should().Be(SchedulerAccess.Operate);
        asked.Triggers.Should().Equal(triggerKey);
        asked.User.Identity!.Name.Should().Be(OperatorUser);

        auditor.Recorded.Should().ContainSingle().Which.Outcome.Should().Be(
            new OperatorActionOutcome(OperatorActionResult.Refused) { Message = "change freeze until 18:00" });
        RecordedLogEntry logged = logs.WithEventId(9015).Should().ContainSingle().Which;
        logged.Level.Should().Be(LogLevel.Warning);
        logged.Message.Should().Contain(OperatorUser).And.Contain("change freeze until 18:00");
    }

    /// <summary>
    /// How the request ended, from what it answered: done after a <c>2xx</c>, not applied after an answer that
    /// says nothing changed and after a <c>404</c>, and failed after an exception.
    /// </summary>
    [Test]
    public async Task TheRecordFollowsTheAnswer()
    {
        Api api = StartWithFake();
        A.CallTo(() => api.Scheduler.PauseTrigger(A<TriggerKey>._, A<CancellationToken>._)).Returns(true);
        InvalidOperationException failure = new("the store is gone");
        A.CallTo(() => api.Scheduler.DeleteJob(A<JobKey>._, A<CancellationToken>._)).ThrowsAsync(failure);

        (await Answered(api.Post($"triggers/{triggerKey.Group}/{triggerKey.Name}/pause", body: null))).Should().Be(HttpStatusCode.OK);
        (await Answered(api.Post($"triggers/{triggerKey.Group}/{triggerKey.Name}/resume", body: null))).Should().Be(HttpStatusCode.OK);
        (await Answered(api.Client.DeleteAsync($"schedulers/nowhere/jobs/{jobKey.Group}/{jobKey.Name}"))).Should().Be(HttpStatusCode.NotFound);
        (await Answered(api.Client.DeleteAsync($"schedulers/{TestData.SchedulerName}/jobs/{jobKey.Group}/{jobKey.Name}"))).Should().Be(HttpStatusCode.InternalServerError);

        List<(OperatorAction Action, OperatorActionOutcome Outcome)> recorded = auditor.Recorded;
        recorded.Select(record => (record.Action.Operation, record.Outcome.Result)).Should().Equal(
            ("PauseTrigger", OperatorActionResult.Done),
            ("ResumeTrigger", OperatorActionResult.NotApplied),
            ("DeleteJob", OperatorActionResult.NotApplied),
            ("DeleteJob", OperatorActionResult.Failed));
        recorded[2].Action.SchedulerName.Should().Be("nowhere", "the auditor is asked before the scheduler is looked up, as a role is");
        recorded[3].Outcome.Exception.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be("the store is gone");
    }

    /// <summary>
    /// A change the caller's role does not allow is recorded as refused with the role it needed, the auditor
    /// unasked; a run refused for the job data it carries is recorded at Administer, with its requester.
    /// </summary>
    [Test]
    public async Task ARoleRefusalIsRecordedAsRefusedWithTheRole()
    {
        Api api = StartWithFake(RoleAuthenticationExtensions.OperatorRolesPolicy);

        (await Answered(api.Client.DeleteAsync($"schedulers/{TestData.SchedulerName}/jobs/{jobKey.Group}/{jobKey.Name}"))).Should().Be(HttpStatusCode.Forbidden);
        (await Answered(api.Post($"jobs/{jobKey.Group}/{jobKey.Name}/trigger", new { jobData = new { command = "rm" } }))).Should().Be(HttpStatusCode.Forbidden);

        auditor.Asked.Should().BeEmpty("the operation policy said no first");
        List<(OperatorAction Action, OperatorActionOutcome Outcome)> recorded = auditor.Recorded;
        recorded.Should().HaveCount(2);
        recorded[0].Action.Operation.Should().Be("DeleteJob");
        recorded[0].Action.Jobs.Should().Equal(jobKey);
        recorded[0].Action.Access.Should().Be(SchedulerAccess.Administer);
        recorded[0].Outcome.Should().Be(new OperatorActionOutcome(OperatorActionResult.Refused) { Message = "needs Administer" });
        recorded[1].Action.Operation.Should().Be("TriggerJob");
        recorded[1].Action.Access.Should().Be(SchedulerAccess.Administer);
        recorded[1].Action.RequestedBy.Should().Be(OperatorUser);
        api.ReachedTheScheduler().Should().BeNull();
    }

    /// <summary>
    /// A key-set route's action lists every key its body names, and a group route's the group filter as the query
    /// gave it, beside the pause's reason and requester.
    /// </summary>
    [Test]
    public async Task AKeySetRoutesActionListsItsKeysAndAGroupRoutesItsFilter()
    {
        Api api = StartWithFake();

        await Answered(api.Post("jobs/delete", new { jobs = new[] { new { name = "a", group = "billing" }, new { name = "b", group = "billing" } } }));
        await Answered(api.Post("triggers/keys/resume", new { triggers = new[] { new { name = "c", group = "reports" } } }));
        await Answered(api.Post("triggers/pause?groupStartsWith=rep", new { reason = "quiet hours" }));

        List<OperatorAction> asked = auditor.Asked;
        asked.Select(action => action.Operation).Should().Equal("DeleteJobs", "ResumeTriggerKeys", "PauseTriggers");
        asked[0].Jobs.Should().Equal(new JobKey("a", "billing"), new JobKey("b", "billing"));
        asked[1].Triggers.Should().Equal(new TriggerKey("c", "reports"));
        asked[2].Group.Should().Be(NameMatcher.NameStartsWith("rep"));
        asked[2].Reason.Should().Be("quiet hours");
        asked[2].RequestedBy.Should().Be(OperatorUser, "a pause whose body names nobody is the caller's");
    }

    /// <summary>
    /// The auditor sees who called beside who the body names, so an application can refuse a caller naming
    /// somebody else, which the API itself allows an Operate caller (#4504).
    /// </summary>
    [Test]
    public async Task TheAuditorSeesTheCallerBesideTheRequesterTheBodyNames()
    {
        auditor.Decide = static action => action.RequestedBy is { } named && named != action.User.Identity?.Name
            ? OperatorActionDecision.Refuse("only you can ask for a run in your name")
            : OperatorActionDecision.Allow();
        Api api = StartWithFake();

        using HttpResponseMessage forSomebodyElse = await api.Post($"jobs/{jobKey.Group}/{jobKey.Name}/trigger", new { requestedBy = "someone-else" });
        using HttpResponseMessage forThemselves = await api.Post($"jobs/{jobKey.Group}/{jobKey.Name}/trigger", body: null);

        forSomebodyElse.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Detail(forSomebodyElse)).Should().EndWith(": only you can ask for a run in your name");
        forThemselves.StatusCode.Should().Be(HttpStatusCode.OK);

        auditor.Asked.Select(action => (action.User.Identity!.Name, action.RequestedBy)).Should().Equal(
            (OperatorUser, "someone-else"),
            (OperatorUser, OperatorUser));
        A.CallTo(() => api.Scheduler.TriggerJob(A<JobKey>._, A<JobDataMap?>._, A<CancellationToken>._)).MustHaveHappenedOnceExactly();
    }

    /// <summary>
    /// <see cref="OperatorActionDecision.Allow(string?)" /> names who the scheduler records as having asked: on the
    /// run, on each slot of a backfill, and on the pause — resolved before the helper runs, and replaced when it
    /// does.
    /// </summary>
    [Test]
    public async Task AnAuditorNamesTheRequesterOfARunABackfillAndAPause()
    {
        auditor.Decide = static _ => OperatorActionDecision.Allow("audit:7");
        (Api api, DateTimeOffset hour) = await StartWithScheduler();

        (await Answered(api.Post($"jobs/{jobKey.Group}/{jobKey.Name}/trigger", body: null))).Should().Be(HttpStatusCode.OK);
        (await Answered(api.Post($"triggers/{triggerKey.Group}/{triggerKey.Name}/pause", new { reason = "maintenance" }))).Should().Be(HttpStatusCode.OK);
        (await Answered(api.Post($"triggers/{triggerKey.Group}/{triggerKey.Name}/backfill", new { from = hour.AddHours(-2), to = hour }))).Should().Be(HttpStatusCode.OK);

        List<ITrigger> ofJob = await api.Scheduler.GetTriggersOfJob(jobKey);
        ofJob.Where(trigger => !trigger.Key.Equals(triggerKey) && !trigger.Key.Group.StartsWith("backfill:", StringComparison.Ordinal))
            .Should().ContainSingle("the run is one trigger").Which.JobDataMap[SchedulerConstants.RequestedBy].Should().Be("audit:7");
        List<TriggerKey> slots = await api.Scheduler.GetTriggerKeys(GroupMatcher<TriggerKey>.GroupEquals("backfill:" + triggerKey.Group));
        slots.Should().HaveCount(2);
        foreach (TriggerKey slot in slots)
        {
            (await api.Scheduler.GetTrigger(slot))!.JobDataMap[SchedulerConstants.RequestedBy].Should().Be("audit:7");
        }

        PauseInfo pause = (await api.Scheduler.GetTriggerPause(triggerKey))!;
        pause.RequestedBy.Should().Be("audit:7");
        pause.Reason.Should().Be("maintenance");

        auditor.Asked.Select(action => action.RequestedBy).Should().Equal(OperatorUser, OperatorUser, OperatorUser);
        auditor.Recorded.Should().HaveCount(3).And.OnlyContain(record => record.Action.RequestedBy == "audit:7" && record.Outcome.Result == OperatorActionResult.Done);
    }

    /// <summary>
    /// A caller that goes away while the change is being made is still recorded, as failed: the record's token is
    /// not the request's, and the change may have been made.
    /// </summary>
    [Test]
    public async Task AnAbortedRequestIsStillRecorded()
    {
        Api api = StartWithFake();
        using CancellationTokenSource caller = new();
        A.CallTo(() => api.Scheduler.PauseTrigger(A<TriggerKey>._, A<CancellationToken>._))
            .ReturnsLazily(call => GoAwayWhilePausing(caller, call.GetArgument<CancellationToken>(1)));

        Func<Task> pause = () => api.Post($"triggers/{triggerKey.Group}/{triggerKey.Name}/pause", body: null, caller.Token);
        await pause.Should().ThrowAsync<OperationCanceledException>();

        await Eventually.Until(() => auditor.Recorded.Count == 1);
        OperatorActionOutcome outcome = auditor.Recorded[0].Outcome;
        outcome.Result.Should().Be(OperatorActionResult.Failed);
        outcome.Message.Should().StartWith("the caller went away");
        auditor.RecordTokens[0].IsCancellationRequested.Should().BeFalse("the record is not cancelled with the request");
    }

    /// <summary>
    /// An auditor that throws while deciding refuses the change — the audit is mandatory — with "the audit could not
    /// be written", logged as <c>9016</c>.
    /// </summary>
    [Test]
    public async Task AnAuditorThatThrowsWhileAuthorizingRefusesTheChange()
    {
        auditor.AuthorizeThrows = new InvalidOperationException("the audit database is down");
        Api api = StartWithFake();

        using HttpResponseMessage response = await api.Post($"triggers/{triggerKey.Group}/{triggerKey.Name}/pause", body: null);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await Detail(response)).Should().Be($"Not authorized for PauseTrigger on scheduler {TestData.SchedulerName}: the audit could not be written");
        api.ReachedTheScheduler().Should().BeNull();
        RecordedLogEntry logged = logs.WithEventId(9016).Should().ContainSingle().Which;
        logged.Level.Should().Be(LogLevel.Error);
        logged.Message.Should().Contain("RecordingAuditor").And.Contain("PauseTrigger");
    }

    /// <summary>
    /// An auditor that throws while recording leaves the answer as it was — the change was made — and is logged as
    /// <c>9017</c>.
    /// </summary>
    [Test]
    public async Task AnAuditorThatThrowsWhileRecordingLeavesTheAnswer()
    {
        auditor.RecordThrows = new InvalidOperationException("the audit database is down");
        Api api = StartWithFake();
        A.CallTo(() => api.Scheduler.PauseTrigger(A<TriggerKey>._, A<CancellationToken>._)).Returns(true);

        using HttpResponseMessage response = await api.Post($"triggers/{triggerKey.Group}/{triggerKey.Name}/pause", body: null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be("{\"applied\":true}");
        RecordedLogEntry logged = logs.WithEventId(9017).Should().ContainSingle().Which;
        logged.Level.Should().Be(LogLevel.Error);
        logged.Message.Should().Contain("PauseTrigger").And.Contain("Done");
    }

    /// <summary>
    /// With no auditor registered the API asks nothing and records nothing: the audit is inactive.
    /// </summary>
    [Test]
    public async Task WithoutAnAuditorTheAuditIsInactive()
    {
        Api api = StartWithFake(registerAuditor: false);
        A.CallTo(() => api.Scheduler.PauseTrigger(A<TriggerKey>._, A<CancellationToken>._)).Returns(true);

        (await Answered(api.Post($"triggers/{triggerKey.Group}/{triggerKey.Name}/pause", body: null))).Should().Be(HttpStatusCode.OK);

        api.Factory.Services.GetRequiredService<OperatorAudit>().IsActive.Should().BeFalse();
        auditor.Asked.Should().BeEmpty();
    }

    /// <summary>
    /// The caller goes away while the scheduler is pausing, which then waits on the request's token as every
    /// endpoint's work does.
    /// </summary>
    private static async ValueTask<bool> GoAwayWhilePausing(CancellationTokenSource caller, CancellationToken requestAborted)
    {
        await caller.CancelAsync();
        await Task.Delay(Timeout.Infinite, requestAborted);
        return true;
    }

    private static async Task<HttpStatusCode> Answered(Task<HttpResponseMessage> sending)
    {
        using HttpResponseMessage response = await sending;
        return response.StatusCode;
    }

    private static async Task<string?> Detail(HttpResponseMessage response)
    {
        using JsonDocument problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return problem.RootElement.GetProperty("detail").GetString();
    }

    private Api StartWithFake(string? policy = null, bool registerAuditor = true)
    {
        WebApplicationFactory<Program> application = Host(TestData.SchedulerName, policy, registerAuditor, services => { });

        IScheduler scheduler = A.Fake<IScheduler>();
        A.CallTo(() => scheduler.SchedulerName).Returns(TestData.SchedulerName);

        ISchedulerRepository repository = application.Services.GetRequiredService<ISchedulerRepository>();
        foreach (IScheduler bound in repository.LookupAll())
        {
            repository.Remove(bound.SchedulerName);
        }

        repository.Bind(scheduler);
        return new Api(TestData.SchedulerName, scheduler, ClientFor(application), application);
    }

    private async Task<(Api Api, DateTimeOffset Hour)> StartWithScheduler()
    {
        string schedulerName = $"audited-{Guid.NewGuid():N}";
        WebApplicationFactory<Program> application = Host(schedulerName, policy: null, registerAuditor: true, services => services.AddQuartz(schedulerName, quartz => quartz.UseInMemoryStore()));

        IScheduler scheduler = await application.Services.GetRequiredKeyedService<ISchedulerFactory>(schedulerName).GetScheduler();
        schedulers.Add(scheduler);

        DateTimeOffset now = TimeProvider.System.GetUtcNow();
        DateTimeOffset hour = new(now.Year, now.Month, now.Day, now.Hour, 0, 0, TimeSpan.Zero);
        await scheduler.ScheduleJob(
            JobBuilder.Create<DummyJob>().WithIdentity(jobKey).Build(),
            TriggerBuilder.Create()
                .WithIdentity(triggerKey)
                .ForJob(jobKey)
                .StartAt(hour.AddDays(-2))
                .WithCronSchedule("0 0 * * * ?", cron => cron.InTimeZone(TimeZoneInfo.Utc))
                .Build());

        return (new Api(schedulerName, scheduler, ClientFor(application), application), hour);
    }

    private WebApplicationFactory<Program> Host(string schedulerName, string? policy, bool registerAuditor, Action<IServiceCollection> configure)
    {
        TestContentRoot.Apply();

        WebApplicationFactory<Program> root = new();
        factories.Add(root);

        WebApplicationFactory<Program> application = root.WithWebHostBuilder(builder =>
        {
            builder.ConfigureLogging(logging => logging.AddProvider(logs));
            builder.ConfigureServices(services =>
            {
                services.AddRoleAuthorization();
                services.AddQuartzHttpApi(options => options.OperationAuthorizationPolicy = policy);
                if (registerAuditor)
                {
                    services.AddSingleton<IOperatorActionAuditor>(auditor);
                }

                configure(services);
            });
        });
        factories.Add(application);
        return application;
    }

    private static HttpClient ClientFor(WebApplicationFactory<Program> application)
    {
        HttpClient client = application.CreateClient();
        client.DefaultRequestHeaders.Add(RoleAuthenticationHandler.RoleHeaderName, Operator);
        return client;
    }

    private sealed record Api(string SchedulerName, IScheduler Scheduler, HttpClient Client, WebApplicationFactory<Program> Factory)
    {
        public Task<HttpResponseMessage> Post(string path, object? body, CancellationToken cancellationToken = default)
        {
            StringContent? content = body is null ? null : new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            return Client.PostAsync($"schedulers/{SchedulerName}/{path}", content, cancellationToken);
        }

        /// <summary>The first call to the scheduler that did work rather than read a property, or null for none.</summary>
        public string? ReachedTheScheduler()
        {
            return Fake.GetCalls(Scheduler)
                .Select(call => call.Method)
                .Where(method => !method.IsSpecialName)
                .Select(method => method.Name)
                .FirstOrDefault();
        }
    }
}
