using System.Net;
using System.Runtime.CompilerServices;
using System.Text;

using AwesomeAssertions.Execution;

using FakeItEasy;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

using Quartz.Extensibility;
using Quartz.Tests.AspNetCore.Support;

namespace Quartz.Tests.AspNetCore.HttpApi;

/// <summary>
/// Pins the JSON bodies the HTTP API puts on the wire.
/// </summary>
/// <remarks>
/// <para>
/// Every other test in this folder reads the API through <see cref="HttpScheduler" />, which means a
/// serializer change that renamed, dropped or re-cased a field would keep passing as long as both ends
/// changed together — and every consumer that is not this client would break. So these tests speak raw
/// <see cref="HttpClient" /> and snapshot the bytes.
/// </para>
/// <para>
/// The data comes from <see cref="TestData.Wire" />, which is fixed instants and UTC throughout, so
/// almost nothing here needs scrubbing. Reviewing a diff on one of these files means asking whether
/// the API's consumers were meant to see it.
/// </para>
/// </remarks>
public class WireFormatSnapshotTest : WebApiTest
{
    private const string SchedulerUrl = "schedulers/" + TestData.SchedulerName;

    private static readonly JobKey jobKey = TestData.JobDetail.Key;

    [Test]
    public async Task JobDetailBody()
    {
        A.CallTo(() => FakeScheduler.GetJobDetail(jobKey, A<CancellationToken>._)).Returns(TestData.JobDetail);

        string body = await Get($"{SchedulerUrl}/jobs/{jobKey.Group}/{jobKey.Name}");
        await VerifyBody(body);
    }

    /// <summary>
    /// The same body for a job whose type this process cannot resolve. The two attribute-derived flags
    /// are the only fields that differ, and they are <c>null</c> rather than <c>false</c>: nothing here
    /// knows what the type says, and reporting "not disallowed" would be an invention that a reader
    /// holding the assembly would then have to unlearn.
    /// </summary>
    [Test]
    public async Task JobDetailBodyForATypeThatResolvesNowhere()
    {
        JobKey unresolvableKey = new("UnresolvableJob", "DummyGroup");
        A.CallTo(() => FakeScheduler.GetJobDetail(unresolvableKey, A<CancellationToken>._)).Returns(
            JobBuilder.Create()
                .OfType((JobType) "Quartz.Tests.AspNetCore.NoSuchJob, No.Such.Assembly")
                .WithIdentity(unresolvableKey)
                .StoreDurably()
                .Build());

        string body = await Get($"{SchedulerUrl}/jobs/{unresolvableKey.Group}/{unresolvableKey.Name}");
        await VerifyBody(body);
    }

    [Test]
    public async Task SimpleTriggerBody() => await VerifyTriggerBody(TestData.Wire.SimpleTrigger);

    [Test]
    public async Task CronTriggerBody() => await VerifyTriggerBody(TestData.Wire.CronTrigger);

    [Test]
    public async Task CalendarIntervalTriggerBody() => await VerifyTriggerBody(TestData.Wire.CalendarIntervalTrigger);

    [Test]
    public async Task DailyTimeIntervalTriggerBody() => await VerifyTriggerBody(TestData.Wire.DailyTimeIntervalTrigger);

    [Test]
    public async Task RecurrenceTriggerBody() => await VerifyTriggerBody(TestData.Wire.RecurrenceTrigger);

    /// <summary>
    /// The trigger whose execution group, retry policy, retry attempt and node pin are all set, which
    /// every other trigger body shows only at its default.
    /// </summary>
    /// <remarks>
    /// These four are what a non-.NET client reads to know which limit bucket a trigger counts against,
    /// how it retries and which node holds it. Their default shape is pinned five times over; the shape
    /// they take when used was pinned nowhere, which made renaming or re-casing any of them free.
    /// </remarks>
    [Test]
    public async Task AnnotatedTriggerBody() => await VerifyTriggerBody(TestData.Wire.AnnotatedTrigger);

    [Test]
    public async Task CalendarBody()
    {
        A.CallTo(() => FakeScheduler.GetCalendar("HolidayCalendar", A<CancellationToken>._)).Returns(TestData.Wire.HolidayCalendar);

        string body = await Get($"{SchedulerUrl}/calendars/HolidayCalendar");
        await VerifyBody(body);
    }

    [Test]
    public async Task PagedListingBody()
    {
        // one page of a larger result: the envelope has to carry both the "there is more" flag and the
        // total the caller asked to be counted
        A.CallTo(() => FakeScheduler.QueryJobs(A<JobQuery>._, A<CancellationToken>._))
            .Returns(new PagedResult<JobHeader>([JobHeaderFor(TestData.JobDetail)], HasMore: true, TotalCount: 5));

        string body = await Get($"{SchedulerUrl}/jobs?skip=2&take=1&includeTotalCount=true");
        await VerifyBody(body);
    }

    [Test]
    public async Task TriggerListingBody()
    {
        // the trigger listing is where the wire's enums live: a header carries the trigger's state, and
        // it goes out as its name for the same reason the trigger body's repeatIntervalUnit does.
        // Two shapes in one page: a paused trigger, whose continuation members are nulls rather than
        // missing properties and whose pause says why, and one waiting on another trigger's firing -
        // whose condition goes out as the outcomes it names rather than as the integer the column holds,
        // and whose pause is a null.
        A.CallTo(() => FakeScheduler.QueryTriggers(A<TriggerQuery>._, A<CancellationToken>._))
            .Returns(new PagedResult<TriggerHeader>(
                [
                    TriggerHeaderFor(TestData.Wire.CronTrigger, TriggerState.Paused) with { Pause = WirePause },
                    TriggerHeaderFor(TestData.Wire.CronTrigger, TriggerState.Awaiting) with
                    {
                        Key = new TriggerKey("AwaitingTriggerKey", "CronTriggerGroup"),
                        ContinuesAfter = new TriggerKey("CronTriggerKey", "CronTriggerGroup"),
                        ContinuationCondition = ContinuationCondition.OnFailure | ContinuationCondition.OnCancellation
                    }
                ],
                HasMore: false,
                TotalCount: null));

        // From 4.8 each row carries its schedule in words and the expression it is written in, from the page's
        // triggers read in one go; a row whose trigger was not read carries neither, as nulls.
        A.CallTo(() => FakeScheduler.GetTriggers(A<IReadOnlyCollection<TriggerKey>>._, A<CancellationToken>._))
            .Returns(new List<ITrigger> { TestData.Wire.CronTrigger });

        string body = await Get($"{SchedulerUrl}/triggers");
        await VerifyBody(body);
    }

    [Test]
    public async Task FireInstanceListingBody()
    {
        // Both shapes in one page: a running firing with every member populated, and a reserved one
        // whose job key, scheduled time and execution group are all absent. The state goes out as its
        // name, and the absent members as nulls rather than as missing properties.
        A.CallTo(() => FakeScheduler.QueryFireInstances(A<FireInstanceQuery>._, A<CancellationToken>._))
            .Returns(new PagedResult<FireInstance>(
                [TestData.ExecutingFireInstance, TestData.AcquiredFireInstance],
                HasMore: false,
                TotalCount: 2));

        string body = await Get($"{SchedulerUrl}/jobs/fire-instances?includeTotalCount=true&state=Any");
        await VerifyBody(body);
    }

    [Test]
    public async Task ClusterNodesBody()
    {
        // Three shapes in one body: the node answering, a peer the cluster has given up on, and one
        // whose store keeps no check-in history at all. The state goes out as its name, the interval as
        // a TimeSpan like every other duration the API carries, and the absent times as nulls rather
        // than as zeros or as missing properties.
        A.CallTo(() => FakeScheduler.QueryClusterNodes(A<CancellationToken>._))
            .Returns(new List<ClusterNode>
            {
                TestData.CurrentClusterNode,
                TestData.FailedClusterNode,
                TestData.ClusterNodeWithoutCheckIn
            });

        string body = await Get($"{SchedulerUrl}/nodes");
        await VerifyBody(body);
    }

    /// <summary>
    /// A pause as the wire carries it: the two texts, and the instant in the round-trip form every other
    /// instant on this wire takes.
    /// </summary>
    private static readonly PauseInfo WirePause = new(
        "nightly load delayed", "ops@example.com", new DateTimeOffset(2031, 6, 17, 10, 0, 0, TimeSpan.Zero));

    [Test]
    public async Task PausedTriggerStateBody()
    {
        TriggerKey triggerKey = TestData.Wire.CronTrigger.Key;
        A.CallTo(() => FakeScheduler.GetTriggerState(triggerKey, A<CancellationToken>._)).Returns(TriggerState.Paused);
        A.CallTo(() => FakeScheduler.GetTriggerPause(triggerKey, A<CancellationToken>._)).Returns(WirePause);

        string body = await Get($"{SchedulerUrl}/triggers/{triggerKey.Group}/{triggerKey.Name}/state");
        await VerifyBody(body);
    }

    [Test]
    public async Task PausedGroupBody()
    {
        A.CallTo(() => FakeScheduler.QueryJobGroups(A<JobGroupQuery>._, A<CancellationToken>._))
            .Returns(new PagedResult<JobGroup>([new JobGroup("reports", Paused: true)], HasMore: false));
        A.CallTo(() => FakeScheduler.GetJobGroupPause("reports", A<CancellationToken>._)).Returns(WirePause);

        string body = await Get($"{SchedulerUrl}/jobs/groups/reports/paused");
        await VerifyBody(body);
    }

    [Test]
    public async Task TriggerStateBody()
    {
        TriggerKey triggerKey = TestData.Wire.CronTrigger.Key;
        A.CallTo(() => FakeScheduler.GetTriggerState(triggerKey, A<CancellationToken>._)).Returns(TriggerState.Blocked);

        string body = await Get($"{SchedulerUrl}/triggers/{triggerKey.Group}/{triggerKey.Name}/state");
        await VerifyBody(body);
    }

    /// <summary>
    /// A trigger's upcoming fire times: one array of UTC instants, from the trigger's next fire time on.
    /// </summary>
    [Test]
    public async Task TriggerFireTimesBody()
    {
        TriggerKey triggerKey = TestData.Wire.CronTrigger.Key;
        A.CallTo(() => FakeScheduler.GetTrigger(triggerKey, A<CancellationToken>._)).Returns(TestData.Wire.CronTrigger);
        A.CallTo(() => FakeScheduler.GetCalendar("SomeCalendar", A<CancellationToken>._)).Returns(TestData.Wire.HolidayCalendar);

        string body = await Get($"{SchedulerUrl}/triggers/{triggerKey.Group}/{triggerKey.Name}/fire-times?count=3");
        await VerifyBody(body);
    }

    /// <summary>
    /// The scheduler listing, whose two shapes are the point of it: a scheduler that exists, and a
    /// registration nothing has built.
    /// </summary>
    /// <remarks>
    /// The test application registers a default scheduler and never builds it, so the second shape is
    /// there without arranging anything — <c>status</c> and <c>schedulerInstanceId</c> both <c>null</c>,
    /// rather than the entry being missing as it was before the listing read the registry. <c>origin</c>
    /// goes out as its name, like every other enum on this wire.
    /// </remarks>
    [Test]
    public async Task SchedulerListingBody()
    {
        A.CallTo(() => FakeScheduler.Status).Returns(SchedulerStatus.Running);

        string body = await Get("schedulers");
        await VerifyBody(body);
    }

    [Test]
    public async Task SchedulerBody()
    {
        A.CallTo(() => FakeScheduler.GetMetadata(A<CancellationToken>._)).Returns(TestData.Wire.Metadata);
        A.CallTo(() => FakeScheduler.Status).Returns(TestData.Wire.Metadata.Status);

        string body = await Get(SchedulerUrl);
        await VerifyBody(body);
    }

    /// <summary>
    /// The scheduler context, which is the one body whose values the application chose the types of.
    /// </summary>
    /// <remarks>
    /// Every one of them goes out as a JSON string: the context is a <c>Map&lt;String, Object&gt;</c> in
    /// the scheduler's own process, and text is what a remote reader can use. The number and the instant
    /// are here to pin the rendering as invariant — an <c>int</c> must not pick up a group separator and
    /// a <c>DateTimeOffset</c> must not pick up the server's date format — and the null to say an absent
    /// value stays absent rather than becoming the empty string.
    /// </remarks>
    [Test]
    public async Task SchedulerContextBody()
    {
        A.CallTo(() => FakeScheduler.Context).Returns(new SchedulerContext
        {
            { "tenant", "acme" },
            { "retries", 4352 },
            { "activeFrom", new DateTimeOffset(2025, 6, 1, 12, 30, 0, TimeSpan.Zero) },
            { "nothing", null }
        });

        string body = await Get($"{SchedulerUrl}/context");
        await VerifyBody(body);
    }

    [Test]
    public async Task AppliedJobKeysBody()
    {
        // a key-set pause answers with the keys it applied to: the plural of {"applied": bool}. The key
        // the store did not find is absent from the answer rather than present with a false beside it.
        A.CallTo(() => FakeScheduler.PauseJobs(A<IReadOnlyCollection<JobKey>>._, A<CancellationToken>._))
            .Returns(new List<JobKey> { new JobKey("first", "group") });

        const string requestJson = """
            {
              "jobs": [
                { "name": "first", "group": "group" },
                { "name": "missing", "group": "group" }
              ]
            }
            """;

        string body = await Post($"{SchedulerUrl}/jobs/keys/pause", requestJson);
        await VerifyBody(body);
    }

    [Test]
    public async Task AppliedTriggerKeysBody()
    {
        A.CallTo(() => FakeScheduler.ResetTriggersFromErrorState(A<IReadOnlyCollection<TriggerKey>>._, A<CancellationToken>._))
            .Returns(new List<TriggerKey> { new TriggerKey("first", "group"), new TriggerKey("second", "group") });

        const string requestJson = """
            {
              "triggers": [
                { "name": "first", "group": "group" },
                { "name": "second", "group": "group" }
              ]
            }
            """;

        string body = await Post($"{SchedulerUrl}/triggers/keys/reset-from-error-state", requestJson);
        await VerifyBody(body);
    }

    [Test]
    public async Task AppliedKeysBodyIsEmptyWhenNothingApplied()
    {
        A.CallTo(() => FakeScheduler.ResumeTriggers(A<IReadOnlyCollection<TriggerKey>>._, A<CancellationToken>._))
            .Returns(new List<TriggerKey>());

        const string requestJson = """{ "triggers": [ { "name": "first", "group": "group" } ] }""";

        string body = await Post($"{SchedulerUrl}/triggers/keys/resume", requestJson);
        await VerifyBody(body);
    }

    /// <summary>
    /// The trigger-details patch, with every field an update can carry set. This is a body a client
    /// <em>writes</em> rather than one the server does, so it is captured on its way out.
    /// </summary>
    /// <remarks>
    /// Two things here are contract and nothing else pins them: the misfire instruction's schedule
    /// family, which has no counterpart on a trigger and exists so the store can refuse an update aimed
    /// at a trigger of another family, and the node pin travelling as the column pair the triggers table
    /// holds rather than as one string.
    /// </remarks>
    /// <summary>
    /// What a backfill answers: the counts, the first and last slot, and the keys it stored, earliest
    /// slot first.
    /// </summary>
    [Test]
    public async Task BackfillBody()
    {
        ITrigger hourly = TriggerBuilder.Create()
            .WithIdentity("hourly", "reports")
            .ForJob("export", "reports")
            .StartAt(new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero))
            .WithCronSchedule("0 0 * * * ?", cron => cron.InTimeZone(TimeZoneInfo.Utc))
            .Build();
        A.CallTo(() => FakeScheduler.TimeProvider).Returns(new Microsoft.Extensions.Time.Testing.FakeTimeProvider(new DateTimeOffset(2026, 9, 10, 12, 0, 0, TimeSpan.Zero)));
        A.CallTo(() => FakeScheduler.GetTrigger(hourly.Key, A<CancellationToken>._)).Returns(hourly);
        A.CallTo(() => FakeScheduler.GetTriggers(A<IReadOnlyCollection<TriggerKey>>._, A<CancellationToken>._))
            .Returns(new List<ITrigger> { TriggerBuilder.Create().WithIdentity("hourly@2026-09-09T01:00:00Z", "backfill:reports").ForJob("export", "reports").Build() });

        const string requestJson = """
            {
              "from": "2026-09-09T00:00:00+00:00",
              "to": "2026-09-09T03:00:00+00:00",
              "maxSlots": 10,
              "spacing": "00:00:30",
              "executionGroup": "backfills"
            }
            """;

        string body = await Post($"{SchedulerUrl}/triggers/reports/hourly/backfill", requestJson);
        await VerifyBody(body);
    }

    [Test]
    public async Task UpdateTriggerDetailsRequestBody()
    {
        string body = await CapturedUpdateBody(new TriggerDetailsUpdate()
            .WithDescription("nightly export")
            .WithPriority(8)
            .WithJobDataMap(new JobDataMap { { "region", "eu-west" }, { "batchSize", 500 } })
            .WithCalendarName("HolidayCalendar")
            .WithMisfireInstruction(CronTriggerMisfireInstruction.DoNothing)
            .WithPreferredNode(PreferredNode.For("node-a"))
            .WithExecutionGroup("imports")
            .WithRetryPolicy(RetryPolicy.Fixed(3, TimeSpan.FromSeconds(30)))
            .WithOverlapPolicy(OverlapPolicy.Skip)
            .WithMisfireThreshold(TimeSpan.FromMinutes(5))
            .WithMeasureIntervalFromCompletion(true));

        await VerifyBody(body);
    }

    /// <summary>
    /// The same body when the caller asked for two changes: one member set to a value, one cleared, and
    /// the six it never named absent altogether.
    /// </summary>
    /// <remarks>
    /// Absent and <c>null</c> are the two halves of the patch and they mean opposite things, so a body
    /// that wrote every member as <c>null</c> would read as "clear everything". That is what this pins.
    /// </remarks>
    [Test]
    public async Task UpdateTriggerDetailsRequestBodyCarriesOnlyWhatWasSet()
    {
        string body = await CapturedUpdateBody(new TriggerDetailsUpdate()
            .WithPriority(3)
            .WithCalendarName(null));

        await VerifyBody(body);
    }

    /// <summary>
    /// The key-set trigger pause a client writes when the pause says why: the keys, which is the whole body
    /// a host before 4.4 reads, with the reason and the requester beside them.
    /// </summary>
    [Test]
    public async Task TriggerKeySetPauseRequestBody()
    {
        A.CallTo(() => FakeScheduler.PauseTriggersWith(A<IReadOnlyCollection<TriggerKey>>._, A<PauseDetails>._, A<CancellationToken>._))
            .Returns(new List<TriggerKey>());

        string body = await CapturedBody(scheduler => scheduler.PauseTriggersWith(
            [new TriggerKey("trigger1", "group1"), new TriggerKey("trigger2", "group1")],
            new PauseDetails { Reason = "vendor API is down until 18:00", RequestedBy = "alice" }).AsTask());

        await VerifyBody(body);
    }

    /// <summary>
    /// The job twin of <see cref="TriggerKeySetPauseRequestBody" />.
    /// </summary>
    [Test]
    public async Task JobKeySetPauseRequestBody()
    {
        A.CallTo(() => FakeScheduler.PauseJobsWith(A<IReadOnlyCollection<JobKey>>._, A<PauseDetails>._, A<CancellationToken>._))
            .Returns(new List<JobKey>());

        string body = await CapturedBody(scheduler => scheduler.PauseJobsWith(
            [new JobKey("job1", "group1")],
            new PauseDetails { Reason = "quarter close" }).AsTask());

        await VerifyBody(body);
    }

    [Test]
    public async Task ValidationProblemDetailsBody()
    {
        // a job detail with no name: the request never reaches the scheduler, and the caller gets the
        // validation message rather than a bare status code
        const string requestJson = """
            {
              "job": { "group": "DummyGroup", "jobType": "Quartz.Tests.AspNetCore.Support.DummyJob" },
              "replace": false
            }
            """;

        string body = await Post($"{SchedulerUrl}/jobs", requestJson, HttpStatusCode.BadRequest);

        A.CallTo(() => FakeScheduler.AddJob(A<IJobDetail>._, A<AddJobOptions>._, A<CancellationToken>._)).MustNotHaveHappened();
        await VerifyBody(body);
    }

    /// <summary>
    /// The other way to earn a 400: the request was well formed, and the scheduler refused it.
    /// </summary>
    /// <remarks>
    /// This body had no pin at all, which is how the two 400 shapes came to differ unnoticed. Read it
    /// beside <see cref="ValidationProblemDetailsBody" />: the members are the same, and only the
    /// <c>detail</c> and the exception name say which layer rejected the request.
    /// </remarks>
    [Test]
    public async Task SchedulerExceptionProblemDetailsBody()
    {
        A.CallTo(() => FakeScheduler.PauseAll(A<CancellationToken>._))
            .Throws(_ => new SchedulerException("The scheduler has been shut down"));

        string body = await Post($"{SchedulerUrl}/pause-all", requestJson: "", HttpStatusCode.BadRequest);
        await VerifyBody(body);
    }

    /// <summary>
    /// A fault the caller cannot act on: the same problem-details members, without the exception type.
    /// </summary>
    /// <remarks>
    /// The client-actionable errors name the type they came from so that a caller can reconstruct and
    /// handle them. A 500 is not one of those, and naming the type behind it would only say something
    /// about this server's internals — so the member's absence here is contract, and pinned as such.
    /// </remarks>
    [Test]
    public async Task ServerFaultProblemDetailsBody()
    {
        A.CallTo(() => FakeScheduler.PauseAll(A<CancellationToken>._))
            .Throws(_ => new InvalidOperationException("Something the API never promised"));

        string body = await Post($"{SchedulerUrl}/pause-all", requestJson: "", HttpStatusCode.InternalServerError);
        await VerifyBody(body);
    }

    [Test]
    public async Task UnknownSchedulerProblemDetailsBody()
    {
        string body = await Get("schedulers/no-such-scheduler", HttpStatusCode.NotFound);
        await VerifyBody(body);
    }

    /// <summary>
    /// One page of execution history.
    /// </summary>
    /// <remarks>
    /// The scheduler's own name is not on the rows — the route named it — while the node's id is on
    /// every one of them, because a cluster's history is several nodes' and a reader has to be able to
    /// tell them apart. The duration goes out as a <see cref="TimeSpan" />, like every other duration on
    /// this wire.
    /// <para>
    /// The row carries what 4.9 adds, a backfill's: due at its slot, six hours back, late by two seconds
    /// from when the backfill started it, and the type of what it threw. The origin goes out as its name,
    /// as every enum on this wire does.
    /// </para>
    /// </remarks>
    [Test]
    public async Task ExecutionHistoryBody()
    {
        string body = await GetWithHistory(
            $"{SchedulerUrl}/history/executions?includeTotalCount=true",
            history => history.AddExecution(new ExecutionHistoryEntry(
                SchedulerName: TestData.SchedulerName,
                SchedulerInstanceId: "TEST_NON_CLUSTERED",
                JobGroup: "DummyGroup",
                JobName: "nightly",
                TriggerGroup: "DummyTriggerGroup",
                TriggerName: "at-midnight",
                FiredAtUtc: HistoryInstant,
                Duration: TimeSpan.FromMilliseconds(1500),
                Succeeded: false,
                ExceptionMessage: "the job threw")
            {
                // Named here so the body is the same on every run; the log is what the listing leaves out.
                EntryId = "3f2a0e5b7d4f1a9e",
                Log = "a line the listing does not carry",
                DueTimeUtc = HistoryInstant.AddHours(-6),
                StartDelay = TimeSpan.FromSeconds(2),
                Origin = FiringOrigin.Backfill,
                ExceptionType = "System.InvalidOperationException"
            }));

        await VerifyBody(body);
    }

    [Test]
    public async Task ExecutionBody()
    {
        // The single-entry route: the same row, with the log the listing leaves out.
        string body = await GetWithHistory(
            $"{SchedulerUrl}/history/executions/3f2a0e5b7d4f1a9e",
            history => history.AddExecution(new ExecutionHistoryEntry(
                SchedulerName: TestData.SchedulerName,
                SchedulerInstanceId: "TEST_NON_CLUSTERED",
                JobGroup: "DummyGroup",
                JobName: "nightly",
                TriggerGroup: "DummyTriggerGroup",
                TriggerName: "at-midnight",
                FiredAtUtc: HistoryInstant,
                Duration: TimeSpan.FromMilliseconds(1500),
                Succeeded: false,
                ExceptionMessage: "the job threw")
            {
                EntryId = "3f2a0e5b7d4f1a9e",
                Log = "2026-08-26T12:00:00.000Z info Reports.NightlyJob: starting\n2026-08-26T12:00:01.500Z fail Reports.NightlyJob: the job threw"
            }));

        await VerifyBody(body);
    }

    [Test]
    public async Task ExecutionBodyWithItems()
    {
        // A run over tenants (#4520): the single-entry route carries its items, failed first, and their counts.
        string body = await GetWithHistory(
            $"{SchedulerUrl}/history/executions/7c1d4e2a9b3f5a60",
            history => history.AddExecution(new ExecutionHistoryEntry(
                SchedulerName: TestData.SchedulerName,
                SchedulerInstanceId: "TEST_NON_CLUSTERED",
                JobGroup: "DummyGroup",
                JobName: "tenants",
                TriggerGroup: "DummyTriggerGroup",
                TriggerName: "at-midnight",
                FiredAtUtc: HistoryInstant,
                Duration: TimeSpan.FromMilliseconds(1500),
                Succeeded: false,
                ExceptionMessage: null)
            {
                EntryId = "7c1d4e2a9b3f5a60",
                Result = JobRunResult.Failed,
                Summary = "1 of 3 items failed: acme. nightly",
                Items = [JobRunItem.Failed("acme", "timed out"), JobRunItem.Skipped("initech"), JobRunItem.Succeeded("globex")],
                ItemCount = 3,
                FailedItemCount = 1
            }));

        await VerifyBody(body);
    }

    [Test]
    public async Task MisfireHistoryBody()
    {
        string body = await GetWithHistory(
            $"{SchedulerUrl}/history/misfires?includeTotalCount=true",
            history => history.AddMisfire(new MisfireHistoryEntry(
                SchedulerName: TestData.SchedulerName,
                SchedulerInstanceId: "TEST_NON_CLUSTERED",
                TriggerGroup: "DummyTriggerGroup",
                TriggerName: "at-midnight",
                JobKey: new JobKey("nightly", "DummyGroup"),
                MisfiredAtUtc: HistoryInstant,
                ScheduledFireTimeUtc: HistoryInstant.AddMinutes(-5))));

        await VerifyBody(body);
    }

    [Test]
    public async Task MisfireCountBody()
    {
        string body = await GetWithHistory(
            $"{SchedulerUrl}/history/misfires/count?since=2026-01-01T00:00:00Z",
            history => history.AddMisfire(new MisfireHistoryEntry(
                SchedulerName: TestData.SchedulerName,
                SchedulerInstanceId: "TEST_NON_CLUSTERED",
                TriggerGroup: "DummyTriggerGroup",
                TriggerName: "at-midnight",
                JobKey: null,
                MisfiredAtUtc: HistoryInstant,
                ScheduledFireTimeUtc: null)));

        await VerifyBody(body);
    }

    /// <summary>
    /// A 4.4 row: what the run achieved, the job's summary, its metrics as an object, and where the run
    /// came from; and, since 4.10, who asked for the manual run (#4504).
    /// </summary>
    [Test]
    public async Task ExecutionHistoryBodyWithTheRunsOutcome()
    {
        string body = await GetWithHistory(
            $"{SchedulerUrl}/history/executions",
            history => history.AddExecution(new ExecutionHistoryEntry(
                SchedulerName: TestData.SchedulerName,
                SchedulerInstanceId: "TEST_NON_CLUSTERED",
                JobGroup: "billing",
                JobName: "release-stale",
                TriggerGroup: "DEFAULT",
                TriggerName: "MT_1",
                FiredAtUtc: HistoryInstant,
                Duration: TimeSpan.FromMilliseconds(250),
                Succeeded: true,
                ExceptionMessage: null)
            {
                EntryId = "5b7d4f1a9e3f2a0e",
                Result = JobRunResult.Skipped,
                Summary = "no stale reservations",
                MetricsJson = """{"scanned":1200,"released":0}""",
                Manual = true,
                FireInstanceId = "TEST_NON_CLUSTERED-17",
                RequestedBy = "alice@example.com"
            }));

        await VerifyBody(body);
    }

    [Test]
    public async Task JobRunStatusListingBody()
    {
        string body = await GetWithHistory(
            $"{SchedulerUrl}/history/job-status?includeTotalCount=true",
            async history =>
            {
                ExecutionHistoryEntry succeeded = new(
                    SchedulerName: TestData.SchedulerName,
                    SchedulerInstanceId: "TEST_NON_CLUSTERED",
                    JobGroup: "billing",
                    JobName: "release-stale",
                    TriggerGroup: "billing",
                    TriggerName: "hourly",
                    FiredAtUtc: HistoryInstant.AddHours(-1),
                    Duration: TimeSpan.FromMilliseconds(250),
                    Succeeded: true,
                    ExceptionMessage: null)
                {
                    EntryId = "1a9e3f2a0e5b7d4f",
                    Result = JobRunResult.Succeeded,
                    Summary = "released 3"
                };

                await history.AddExecution(succeeded);
                await history.AddExecution(succeeded with
                {
                    FiredAtUtc = HistoryInstant,
                    Succeeded = false,
                    ExceptionMessage = "the job threw",
                    EntryId = "3f2a0e5b7d4f1a9e",
                    Result = JobRunResult.Failed,
                    Summary = null
                });
            });

        await VerifyBody(body);
    }

    [Test]
    public async Task TriggerRunStatusListingBody()
    {
        string body = await GetWithHistory(
            $"{SchedulerUrl}/history/trigger-status?includeTotalCount=true",
            async history =>
            {
                ExecutionHistoryEntry succeeded = new(
                    SchedulerName: TestData.SchedulerName,
                    SchedulerInstanceId: "TEST_NON_CLUSTERED",
                    JobGroup: "billing",
                    JobName: "release-stale",
                    TriggerGroup: "billing",
                    TriggerName: "hourly",
                    FiredAtUtc: HistoryInstant.AddHours(-1),
                    Duration: TimeSpan.FromMilliseconds(250),
                    Succeeded: true,
                    ExceptionMessage: null)
                {
                    EntryId = "7d4f1a9e3f2a0e5b",
                    Result = JobRunResult.Succeeded,
                    Summary = "released 3"
                };

                await history.AddExecution(succeeded);
                await history.AddExecution(succeeded with
                {
                    FiredAtUtc = HistoryInstant,
                    Succeeded = false,
                    ExceptionMessage = "the job threw",
                    EntryId = "0e5b7d4f1a9e3f2a",
                    Result = JobRunResult.Failed,
                    Summary = null
                });
            });

        await VerifyBody(body);
    }

    [Test]
    public async Task ExecutionStatisticsBody()
    {
        string firedFrom = Uri.EscapeDataString(HistoryInstant.AddHours(-2).ToString("O"));
        string body = await GetWithHistory(
            $"{SchedulerUrl}/history/statistics?firedFrom={firedFrom}&bucket=01:00:00",
            async history =>
            {
                ExecutionHistoryEntry run = new(
                    SchedulerName: TestData.SchedulerName,
                    SchedulerInstanceId: "TEST_NON_CLUSTERED",
                    JobGroup: "billing",
                    JobName: "release-stale",
                    TriggerGroup: "billing",
                    TriggerName: "hourly",
                    FiredAtUtc: HistoryInstant.AddMinutes(-90),
                    Duration: TimeSpan.FromMilliseconds(100),
                    Succeeded: true,
                    ExceptionMessage: null)
                {
                    Result = JobRunResult.Succeeded
                };

                await history.AddExecution(run);
                await history.AddExecution(run with { FiredAtUtc = HistoryInstant.AddMinutes(-80), Duration = TimeSpan.FromMilliseconds(300), Succeeded = false, Result = JobRunResult.Failed });
                await history.AddExecution(run with { FiredAtUtc = HistoryInstant.AddMinutes(-10), Duration = TimeSpan.FromMilliseconds(50), Result = JobRunResult.Skipped });
            });

        await VerifyBody(body);
    }

    [Test]
    public async Task JobExecutionStatisticsBody()
    {
        string firedFrom = Uri.EscapeDataString(HistoryInstant.AddHours(-2).ToString("O"));
        string body = await GetWithHistory(
            $"{SchedulerUrl}/history/job-statistics?firedFrom={firedFrom}",
            async history =>
            {
                ExecutionHistoryEntry run = new(
                    SchedulerName: TestData.SchedulerName,
                    SchedulerInstanceId: "TEST_NON_CLUSTERED",
                    JobGroup: "billing",
                    JobName: "release-stale",
                    TriggerGroup: "billing",
                    TriggerName: "hourly",
                    FiredAtUtc: HistoryInstant.AddMinutes(-90),
                    Duration: TimeSpan.FromMilliseconds(100),
                    Succeeded: true,
                    ExceptionMessage: null)
                {
                    Result = JobRunResult.Succeeded
                };

                await history.AddExecution(run);
                await history.AddExecution(run with { FiredAtUtc = HistoryInstant.AddMinutes(-80), Duration = TimeSpan.FromMilliseconds(300), Succeeded = false, Result = JobRunResult.Failed });
                await history.AddExecution(run with { FiredAtUtc = HistoryInstant.AddMinutes(-10), Duration = TimeSpan.FromMilliseconds(50), Result = JobRunResult.Skipped });
            });

        await VerifyBody(body);
    }

    /// <summary>
    /// The instant the history bodies are pinned at, fixed like every other instant in these snapshots.
    /// </summary>
    private static readonly DateTimeOffset HistoryInstant = new(2026, 8, 26, 12, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// Seeds the history of a host of its own and reads one of the history routes off it.
    /// </summary>
    /// <remarks>
    /// Its own host because of the retention window: the shipped store forgets what is older than a day,
    /// measured against the wall clock, and the instants in these snapshots are fixed — a shared host
    /// would answer with the row today and with an empty page tomorrow.
    /// </remarks>
    private async Task<string> GetWithHistory(string url, Func<IExecutionHistoryStore, ValueTask> seed)
    {
        TestContentRoot.Apply();
        await using WebApplicationFactory<Program> root = new();
        await using WebApplicationFactory<Program> host = root.WithWebHostBuilder(builder => builder.ConfigureServices(
            services => services.AddQuartzExecutionHistory(options => options.Retention = TimeSpan.FromDays(36_500))));

        using HttpClient httpClient = host.CreateClient();
        host.Services.GetRequiredService<ISchedulerRepository>().Bind(FakeScheduler);
        await seed(host.Services.GetRequiredService<IExecutionHistoryStore>());

        using HttpResponseMessage response = await httpClient.GetAsync(url);
        string body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, $"GET {url} answers 200, body was {body}");
        return body;
    }

    /// <summary>
    /// What a mutating route answers while <see cref="QuartzHttpApiOptions.ReadOnly" /> is set: the
    /// problem details of a refusal, with no exception type — nothing failed, a rule the operator
    /// configured said no.
    /// </summary>
    /// <remarks>
    /// Its own host, because read-only is a property of the API rather than of a request, and the one
    /// every other snapshot here reads is the writable one. The scheduler is never looked up: the
    /// refusal is decided by the route and the options alone.
    /// </remarks>
    [Test]
    public async Task ReadOnlyRefusalProblemDetailsBody()
    {
        TestContentRoot.Apply();
        await using WebApplicationFactory<Program> root = new();
        await using WebApplicationFactory<Program> readOnly = root.WithWebHostBuilder(builder => builder.ConfigureServices(
            services => services.AddQuartzHttpApi(options => options.ReadOnly = true)));

        using HttpClient httpClient = readOnly.CreateClient();
        using HttpResponseMessage response = await httpClient.PostAsync($"{SchedulerUrl}/pause-all", content: null);

        string body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, $"a read-only API refuses a mutation, body was {body}");
        await VerifyBody(body);
    }

    /// <summary>
    /// What a status read answers when the history store behind it keeps no such thing: a <c>501</c>
    /// naming <see cref="NotSupportedException" />, which a client raises again as that.
    /// </summary>
    /// <remarks>
    /// Its own host, with a store that refuses the read in fixed words: the shipped store keeps a status,
    /// and the words of a store that does not name its type.
    /// </remarks>
    [Test]
    public async Task NotServedProblemDetailsBody()
    {
        IExecutionHistoryStore rowsOnly = A.Fake<IExecutionHistoryStore>();
        A.CallTo(() => rowsOnly.QueryJobRunStatuses(A<JobRunStatusQuery>._, A<CancellationToken>._))
            .Throws(new NotSupportedException("The history store keeps no per-job run status."));

        TestContentRoot.Apply();
        await using WebApplicationFactory<Program> root = new();
        await using WebApplicationFactory<Program> host = root.WithWebHostBuilder(builder => builder.ConfigureTestServices(
            services => services.AddSingleton(rowsOnly)));

        using HttpClient httpClient = host.CreateClient();
        host.Services.GetRequiredService<ISchedulerRepository>().Bind(FakeScheduler);

        using HttpResponseMessage response = await httpClient.GetAsync($"{SchedulerUrl}/history/job-status");

        string body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.NotImplemented, $"what serves the read keeps no status, body was {body}");
        await VerifyBody(body);
    }

    [Test]
    public async Task UnknownJobProblemDetailsBody()
    {
        A.CallTo(() => FakeScheduler.GetJobDetail(A<JobKey>._, A<CancellationToken>._)).Returns(null);

        string body = await Get($"{SchedulerUrl}/jobs/DummyGroup/no-such-job", HttpStatusCode.NotFound);
        await VerifyBody(body);
    }

    /// <summary>
    /// The status code an operation answers with is as much of a contract as the body, and the
    /// conventions are not the obvious ones: a mutation that found nothing to change still answers 200
    /// saying so in the body — a flag, or an empty list of applied keys — and only a missing scheduler
    /// or a missing read target is a 404.
    /// </summary>
    [Test]
    public async Task StatusCodesFollowTheApiConventions()
    {
        JobKey existingJob = new("existing", "group");
        JobKey missingJob = new("missing", "group");
        TriggerKey existingTrigger = new("existing", "group");
        TriggerKey missingTrigger = new("missing", "group");

        A.CallTo(() => FakeScheduler.GetJobDetail(existingJob, A<CancellationToken>._)).Returns(TestData.JobDetail);
        A.CallTo(() => FakeScheduler.GetJobDetail(missingJob, A<CancellationToken>._)).Returns(null);
        A.CallTo(() => FakeScheduler.GetTrigger(existingTrigger, A<CancellationToken>._)).Returns(TestData.Wire.SimpleTrigger);
        A.CallTo(() => FakeScheduler.GetTrigger(missingTrigger, A<CancellationToken>._)).Returns(null);
        A.CallTo(() => FakeScheduler.GetCalendar("existing", A<CancellationToken>._)).Returns(TestData.Wire.HolidayCalendar);
        A.CallTo(() => FakeScheduler.GetCalendar("missing", A<CancellationToken>._)).Returns(null);
        A.CallTo(() => FakeScheduler.PauseJob(existingJob, A<CancellationToken>._)).Returns(true);
        A.CallTo(() => FakeScheduler.PauseJob(missingJob, A<CancellationToken>._)).Returns(false);
        A.CallTo(() => FakeScheduler.ResumeJob(existingJob, A<CancellationToken>._)).Returns(true);
        A.CallTo(() => FakeScheduler.PauseJobs(A<IReadOnlyCollection<JobKey>>._, A<CancellationToken>._))
            .Returns(new List<JobKey> { existingJob });
        A.CallTo(() => FakeScheduler.DeleteJob(existingJob, A<CancellationToken>._)).Returns(true);
        A.CallTo(() => FakeScheduler.DeleteJob(missingJob, A<CancellationToken>._)).Returns(false);
        A.CallTo(() => FakeScheduler.DeleteJobs(A<IReadOnlyCollection<JobKey>>._, A<CancellationToken>._))
            .Returns(new List<JobKey> { existingJob });
        A.CallTo(() => FakeScheduler.UnscheduleJobs(A<IReadOnlyCollection<TriggerKey>>._, A<CancellationToken>._))
            .Returns(new List<TriggerKey> { existingTrigger });
        A.CallTo(() => FakeScheduler.DeleteCalendar("existing", A<CancellationToken>._)).Returns(true);
        A.CallTo(() => FakeScheduler.DeleteCalendar("missing", A<CancellationToken>._)).Returns(false);
        A.CallTo(() => FakeScheduler.UnscheduleJob(existingTrigger, A<CancellationToken>._)).Returns(true);
        A.CallTo(() => FakeScheduler.UnscheduleJob(missingTrigger, A<CancellationToken>._)).Returns(false);
        A.CallTo(() => FakeScheduler.Interrupt(existingJob, A<CancellationToken>._)).Returns(true);
        A.CallTo(() => FakeScheduler.Interrupt(missingJob, A<CancellationToken>._)).Returns(false);

        const string addJobJson = """
            {
              "job": {
                "name": "existing",
                "group": "group",
                "jobType": "Quartz.Tests.AspNetCore.Support.DummyJob",
                "durable": true,
                "requestsRecovery": false,
                "concurrentExecutionDisallowed": false,
                "persistJobDataAfterExecution": false,
                "jobDataMap": { "TestKey": "TestValue" }
              },
              "replace": true
            }
            """;

        using HttpClient httpClient = WebApplicationFactory.CreateClient();
        using (new AssertionScope())
        {
            // reads: found is 200, missing is 404 with problem details
            await Row(HttpMethod.Get, $"{SchedulerUrl}/jobs/group/existing", HttpStatusCode.OK);
            await Row(HttpMethod.Get, $"{SchedulerUrl}/jobs/group/missing", HttpStatusCode.NotFound);
            await Row(HttpMethod.Get, $"{SchedulerUrl}/triggers/group/existing", HttpStatusCode.OK);
            await Row(HttpMethod.Get, $"{SchedulerUrl}/triggers/group/missing", HttpStatusCode.NotFound);
            await Row(HttpMethod.Get, $"{SchedulerUrl}/calendars/existing", HttpStatusCode.OK);
            await Row(HttpMethod.Get, $"{SchedulerUrl}/calendars/missing", HttpStatusCode.NotFound);

            // the history reads: a scheduler that has run nothing answers an empty page rather than a
            // 404, because the scheduler exists and its history is empty — and a count with no window
            // is a 400 rather than a count of whatever the store still holds
            // the in-process history counts its rows whether or not includeTotalCount was asked for: it
            // holds them in a list, so the count is free where a job store would pay a second query
            await Row(HttpMethod.Get, $"{SchedulerUrl}/history/executions", HttpStatusCode.OK,
                expectedBody: """{"items":[],"hasMore":false,"totalCount":0}""");
            await Row(HttpMethod.Get, $"{SchedulerUrl}/history/misfires/count?since=2026-01-01T00:00:00Z", HttpStatusCode.OK,
                expectedBody: """{"count":0}""");
            await Row(HttpMethod.Get, $"{SchedulerUrl}/history/misfires/count", HttpStatusCode.BadRequest);

            // an unknown scheduler is a 404 whatever the operation was
            await Row(HttpMethod.Get, "schedulers/no-such-scheduler", HttpStatusCode.NotFound);
            await Row(HttpMethod.Get, "schedulers/no-such-scheduler/history/executions", HttpStatusCode.NotFound);
            await Row(HttpMethod.Get, "schedulers/no-such-scheduler/jobs/group/existing", HttpStatusCode.NotFound);
            await Row(HttpMethod.Post, "schedulers/no-such-scheduler/jobs/group/existing/pause", HttpStatusCode.NotFound);

            // writes that succeeded but produced nothing to say: 200 with an empty body
            await Row(HttpMethod.Post, $"{SchedulerUrl}/jobs", HttpStatusCode.OK, addJobJson, expectedBody: "");
            await Row(HttpMethod.Post, $"{SchedulerUrl}/jobs/group/existing/trigger", HttpStatusCode.OK, expectedBody: "");
            await Row(HttpMethod.Post, $"{SchedulerUrl}/pause-all", HttpStatusCode.OK, expectedBody: "");

            // pause/resume: a key that was not there is not an error, it is 200 with applied=false
            await Row(HttpMethod.Post, $"{SchedulerUrl}/jobs/group/existing/pause", HttpStatusCode.OK, expectedBody: """{"applied":true}""");
            await Row(HttpMethod.Post, $"{SchedulerUrl}/jobs/group/missing/pause", HttpStatusCode.OK, expectedBody: """{"applied":false}""");
            await Row(HttpMethod.Post, $"{SchedulerUrl}/jobs/group/existing/resume", HttpStatusCode.OK, expectedBody: """{"applied":true}""");

            // the key-set forms answer with the keys they applied to — the plural of the same rule, so a
            // key the store did not find is missing from the list rather than an error
            await Row(HttpMethod.Post, $"{SchedulerUrl}/jobs/keys/pause", HttpStatusCode.OK,
                """{"jobs":[{"name":"existing","group":"group"},{"name":"missing","group":"group"}]}""",
                expectedBody: """{"jobs":[{"name":"existing","group":"group"}]}""");

            // ...and a key set with a nameless key never reaches the scheduler
            await Row(HttpMethod.Post, $"{SchedulerUrl}/jobs/keys/pause", HttpStatusCode.BadRequest,
                """{"jobs":[{"group":"group"}]}""");

            // deletes, unschedules and interrupts say the same word: every mutation that can be a
            // no-op answers {"applied": …}, whatever it is a mutation of
            await Row(HttpMethod.Delete, $"{SchedulerUrl}/jobs/group/existing", HttpStatusCode.OK, expectedBody: """{"applied":true}""");
            await Row(HttpMethod.Delete, $"{SchedulerUrl}/jobs/group/missing", HttpStatusCode.OK, expectedBody: """{"applied":false}""");
            await Row(HttpMethod.Delete, $"{SchedulerUrl}/calendars/existing", HttpStatusCode.OK, expectedBody: """{"applied":true}""");
            await Row(HttpMethod.Delete, $"{SchedulerUrl}/calendars/missing", HttpStatusCode.OK, expectedBody: """{"applied":false}""");
            await Row(HttpMethod.Post, $"{SchedulerUrl}/triggers/group/existing/unschedule", HttpStatusCode.OK, expectedBody: """{"applied":true}""");
            await Row(HttpMethod.Post, $"{SchedulerUrl}/triggers/group/missing/unschedule", HttpStatusCode.OK, expectedBody: """{"applied":false}""");
            await Row(HttpMethod.Post, $"{SchedulerUrl}/jobs/group/existing/interrupt", HttpStatusCode.OK, expectedBody: """{"applied":true}""");
            await Row(HttpMethod.Post, $"{SchedulerUrl}/jobs/group/missing/interrupt", HttpStatusCode.OK, expectedBody: """{"applied":false}""");

            // the plural delete and unschedule are key sets, so they answer the way every other key
            // set does: with what they applied to. A partial hit deletes the keys it found and names
            // exactly those, which no single flag could say.
            await Row(HttpMethod.Post, $"{SchedulerUrl}/jobs/delete", HttpStatusCode.OK,
                """{"jobs":[{"name":"existing","group":"group"},{"name":"missing","group":"group"}]}""",
                expectedBody: """{"jobs":[{"name":"existing","group":"group"}]}""");
            await Row(HttpMethod.Post, $"{SchedulerUrl}/triggers/unschedule", HttpStatusCode.OK,
                """{"triggers":[{"name":"existing","group":"group"}]}""",
                expectedBody: """{"triggers":[{"name":"existing","group":"group"}]}""");

            // a malformed request is a 400, never a 404 or a 500
            await Row(HttpMethod.Get, $"{SchedulerUrl}/jobs?skip=-1", HttpStatusCode.BadRequest);
            await Row(HttpMethod.Post, $"{SchedulerUrl}/jobs", HttpStatusCode.BadRequest, """{"replace":true}""");

            // take is read by the endpoint rather than bound by the framework, because ?take=all is a
            // spelling only the endpoint knows - so an unparseable one carries problem details saying so
            await Row(HttpMethod.Get, $"{SchedulerUrl}/jobs?take=not-a-number", HttpStatusCode.BadRequest);

            // ...but a 400 does not always carry a body: a query parameter the framework could not bind
            // never reaches the endpoint, so it answers with the status code alone, where a request the
            // endpoint rejected answers with problem details saying why
            await Row(HttpMethod.Get, $"{SchedulerUrl}/jobs?skip=not-a-number", HttpStatusCode.BadRequest, expectedBody: "");
            await Row(HttpMethod.Get, $"{SchedulerUrl}/triggers?state=not-a-state", HttpStatusCode.BadRequest, expectedBody: "");
        }

        async Task Row(HttpMethod method, string url, HttpStatusCode expectedStatusCode, string? requestJson = null, string? expectedBody = null)
        {
            using HttpRequestMessage request = new(method, url);
            if (requestJson is not null)
            {
                request.Content = new StringContent(requestJson, Encoding.UTF8, "application/json");
            }

            using HttpResponseMessage response = await httpClient.SendAsync(request);
            string body = await response.Content.ReadAsStringAsync();

            response.StatusCode.Should().Be(expectedStatusCode, $"{method} {url} answers {expectedStatusCode:D}, body was {body}");
            if (expectedBody is not null)
            {
                body.Should().Be(expectedBody, $"{method} {url} answers with exactly this body");
            }
        }
    }

    /// <summary>
    /// The JSON <see cref="HttpScheduler" /> puts on the wire for one update, taken off the request as
    /// it leaves rather than rebuilt from the same serializer options — which would pin what this test
    /// believes the client does instead of what it does.
    /// </summary>
    private async Task<string> CapturedUpdateBody(TriggerDetailsUpdate update)
    {
        A.CallTo(() => FakeScheduler.UpdateTriggerDetails(A<TriggerKey>._, A<TriggerDetailsUpdate>._, A<CancellationToken>._)).Returns(true);

        return await CapturedBody(scheduler => scheduler.UpdateTriggerDetails(new TriggerKey("trigger1", "group1"), update).AsTask());
    }

    /// <summary>
    /// The body <see cref="HttpScheduler" /> sends for <paramref name="call" />, captured on its way out.
    /// </summary>
    private async Task<string> CapturedBody(Func<HttpScheduler, Task> call)
    {
        RequestBodyCapture capture = new();
        using HttpClient client = WebApplicationFactory.CreateDefaultClient(capture);
        await using HttpScheduler scheduler = new(TestData.SchedulerName, client);

        await call(scheduler);

        capture.Body.Should().NotBeNull("the client sends a body for this endpoint");
        return capture.Body!;
    }

    private sealed class RequestBodyCapture : DelegatingHandler
    {
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Content is not null)
            {
                Body = await request.Content.ReadAsStringAsync(cancellationToken);
            }

            return await base.SendAsync(request, cancellationToken);
        }
    }

    private async Task VerifyTriggerBody(ITrigger trigger, [CallerMemberName] string testMethod = "")
    {
        A.CallTo(() => FakeScheduler.GetTrigger(trigger.Key, A<CancellationToken>._)).Returns(trigger);

        string body = await Get($"{SchedulerUrl}/triggers/{trigger.Key.Group}/{trigger.Key.Name}");
        await VerifyBody(body, testMethod);
    }

    private async Task<string> Get(string url, HttpStatusCode expectedStatusCode = HttpStatusCode.OK)
    {
        using HttpClient httpClient = WebApplicationFactory.CreateClient();
        using HttpResponseMessage response = await httpClient.GetAsync(url);

        string body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(expectedStatusCode, $"GET {url} answers {expectedStatusCode:D}, body was {body}");
        return body;
    }

    private async Task<string> Post(string url, string requestJson, HttpStatusCode expectedStatusCode = HttpStatusCode.OK)
    {
        using HttpClient httpClient = WebApplicationFactory.CreateClient();
        using StringContent content = new(requestJson, Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await httpClient.PostAsync(url, content);

        string body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(expectedStatusCode, $"POST {url} answers {expectedStatusCode:D}, body was {body}");
        return body;
    }

    /// <summary>
    /// The body as the API wrote it, indented and nothing else: a value's JSON type, an empty job data map
    /// and the instants TestData.Wire fixes are all part of the contract the snapshot pins.
    /// </summary>
    private static Task VerifyBody(string body, [CallerMemberName] string testMethod = "")
    {
        return Snapshot.VerifyJson(body, $"WireFormatSnapshotTest_{testMethod}");
    }

    private static TriggerHeader TriggerHeaderFor(ITrigger trigger, TriggerState state) => new(
        trigger.Key,
        trigger.JobKey,
        Description: trigger.Description,
        TriggerType: "CRON",
        State: state,
        StartTimeUtc: trigger.StartTimeUtc,
        EndTimeUtc: trigger.EndTimeUtc,
        NextFireTimeUtc: trigger.NextFireTimeUtc,
        PreviousFireTimeUtc: trigger.PreviousFireTimeUtc,
        CalendarName: trigger.CalendarName,
        Priority: trigger.Priority,
        ExecutionGroup: trigger.ExecutionGroup,
        RetryPolicy: trigger.RetryPolicy?.ToStoredString(),
        RetryAttempt: trigger.RetryAttempt);

    private static JobHeader JobHeaderFor(IJobDetail jobDetail) => new(
        jobDetail.Key,
        Description: jobDetail.Description,
        JobTypeName: jobDetail.JobType.FullName!,
        Durable: jobDetail.Durable,
        ConcurrentExecutionDisallowed: jobDetail.ConcurrentExecutionDisallowed,
        PersistJobDataAfterExecution: jobDetail.PersistJobDataAfterExecution,
        RequestsRecovery: jobDetail.RequestsRecovery);
}
