using System.Net;
using System.Text;
using System.Text.Json;

using AwesomeAssertions.Execution;

using FakeItEasy;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Quartz.Extensibility;
using Quartz.HttpApiContract;
using Quartz.Serialization.SystemTextJson;
using Quartz.Tests.AspNetCore.Support;
using Quartz.Util;

namespace Quartz.Tests.AspNetCore.HttpApi;

/// <summary>
/// What <see cref="QuartzHttpApiOptions.OperationAuthorizationPolicy" /> does to the API: every route needs
/// the operator role the route table gives it, a trigger-now with job data needs Administer, the listing is
/// what the caller may view, and a refusal is <c>403</c> before anything reaches the scheduler.
/// </summary>
/// <remarks>
/// The policy is a real one, <c>RequireSchedulerRoles</c> over three roles, and the caller is a principal
/// with a role claim. The scheduler is a fake, which records whether a refused call reached it.
/// </remarks>
public sealed class OperationAuthorizationApiTest
{
    private const string Scheduler = "schedulers/" + TestData.SchedulerName;
    private const int RefusedEventId = 9009;

    private readonly List<WebApplicationFactory<Program>> factories = [];
    private readonly RecordingLoggerProvider logs = new();

    private WebApplicationFactory<Program> application = null!;
    private IScheduler scheduler = null!;

    [TearDown]
    public async Task TearDown()
    {
        if (scheduler is not null)
        {
            await scheduler.DisposeAsync();
        }

        // Named as well as enumerated: it is in the list below, and disposing twice is a no-op, but the
        // analyzer reads the field rather than the list.
        if (application is not null)
        {
            await application.DisposeAsync();
        }

        foreach (WebApplicationFactory<Program> factory in factories)
        {
            await factory.DisposeAsync();
        }

        factories.Clear();
        logs.Clear();
    }

    /// <summary>
    /// The first test: with no operation policy every route answers what it did in 4.7, to an anonymous
    /// caller as to any other — no route is refused, and a read-only API refuses exactly the routes that
    /// change something.
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task WithoutAnOperationPolicyTheApiIsWhatItWas(bool readOnly)
    {
        Start(policy: null, readOnly: readOnly);

        List<string> wrong = [];
        foreach (WireRoute route in SweptRoutes())
        {
            HttpStatusCode status = await Send(route, role: null);
            bool refused = status == HttpStatusCode.Forbidden;
            if (refused != (readOnly && route.Mutates))
            {
                wrong.Add($"{route} answered {(int) status}");
            }
        }

        wrong.Should().BeEmpty("with no operation policy only ReadOnly refuses, and only the routes that change something");
    }

    /// <summary>
    /// Every route, asked by each role: refused when the route needs more than the role grants, and
    /// answered — whatever the answer — otherwise.
    /// </summary>
    [TestCase(RoleAuthenticationExtensions.Viewer, SchedulerAccess.View)]
    [TestCase(RoleAuthenticationExtensions.Operator, SchedulerAccess.Operate)]
    [TestCase(RoleAuthenticationExtensions.Administrator, SchedulerAccess.Administer)]
    public async Task EveryRouteNeedsItsLevel(string role, SchedulerAccess granted)
    {
        Start(RoleAuthenticationExtensions.OperatorRolesPolicy);

        List<string> wrong = [];
        foreach (WireRoute route in SweptRoutes())
        {
            HttpStatusCode status = await Send(route, role);
            bool refused = status == HttpStatusCode.Forbidden;
            if (refused != route.Access > granted)
            {
                wrong.Add($"{route} needs {route.Access}; {role} got {(int) status}");
            }
        }

        wrong.Should().BeEmpty();
    }

    /// <summary>
    /// A signed-in caller in no role may do nothing, reads included, and the listing names nothing to them.
    /// </summary>
    [Test]
    public async Task ACallerInNoRoleMayDoNothing()
    {
        Start(RoleAuthenticationExtensions.OperatorRolesPolicy);

        List<string> answered = [];
        foreach (WireRoute route in SweptRoutes().Where(route => route != SchedulerRoutes.GetAllSchedulers))
        {
            HttpStatusCode status = await Send(route, "nobody");
            if (status != HttpStatusCode.Forbidden)
            {
                answered.Add($"{route} answered {(int) status}");
            }
        }

        answered.Should().BeEmpty("a principal in none of the three roles holds no level at all");
        (await ListedFor("nobody")).Should().BeEmpty();
        (await ListedFor(RoleAuthenticationExtensions.Viewer)).Should().Contain(TestData.SchedulerName);
    }

    /// <summary>
    /// Triggering a job now is Operate without job data and Administer with it, asked once the body is read:
    /// a stored <c>NativeJob</c> runs the command its job data names.
    /// </summary>
    [Test]
    public async Task TriggeringWithJobDataIsAnAdministratorsAlone()
    {
        Start(RoleAuthenticationExtensions.OperatorRolesPolicy);
        const string Trigger = Scheduler + "/jobs/reports/nightly/trigger";
        const string WithData = """{"jobData":{"command":"rm -rf /"}}""";

        using (new AssertionScope())
        {
            (await Post(Trigger, RoleAuthenticationExtensions.Operator, body: null)).Should().Be(HttpStatusCode.OK, "no body is no job data");
            (await Post(Trigger, RoleAuthenticationExtensions.Operator, """{"jobData":{}}""")).Should().Be(HttpStatusCode.OK, "an empty map is no job data");
            (await Post(Trigger, RoleAuthenticationExtensions.Operator, WithData)).Should().Be(HttpStatusCode.Forbidden);
            (await Post(Trigger, RoleAuthenticationExtensions.Administrator, WithData)).Should().Be(HttpStatusCode.OK);
        }

        // Every run carries its requester, the authenticated user here; only the administrator's carried data.
        A.CallTo(() => scheduler.TriggerJob(A<JobKey>._, A<JobDataMap?>.That.Matches(map => map != null && map.ContainsKey("command")), A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
        logs.WithEventId(RefusedEventId).Should().ContainSingle()
            .Which.Properties["Operation"].Should().Be("TriggerJob with job data");
    }

    /// <summary>
    /// Who asked for a run travels as the body's <c>requestedBy</c>, not as job data, so an operator who names a
    /// requester through <c>HttpScheduler</c> stays at Operate; the host records it, or the authenticated user
    /// when the body names nobody (#4504).
    /// </summary>
    [Test]
    public async Task AnOperatorRunsAJobNamingARequesterAtOperate()
    {
        Start(RoleAuthenticationExtensions.OperatorRolesPolicy);
        JobKey job = new("nightly", "reports");
        List<JobDataMap?> received = [];
        A.CallTo(() => scheduler.TriggerJob(job, A<JobDataMap?>._, A<CancellationToken>._))
            .Invokes((JobKey _, JobDataMap? map, CancellationToken _) => received.Add(map));

        using HttpClient client = ClientFor(RoleAuthenticationExtensions.Operator);
        await using HttpScheduler remote = new(TestData.SchedulerName, client);

        await remote.TriggerJob(job, new TriggerJobOptions { RequestedBy = "alice" });
        await remote.TriggerJob(job);

        logs.WithEventId(RefusedEventId).Should().BeEmpty("a requester is not job data, so the operator was never refused");
        received.Should().HaveCount(2);
        received[0]!.Should().ContainSingle("the requester is the run's only datum")
            .Which.Should().Be(new KeyValuePair<string, object?>(SchedulerConstants.RequestedBy, "alice"));
        received[1]!.GetString(SchedulerConstants.RequestedBy).Should().Be(RoleAuthenticationExtensions.Operator + "-user",
            "a body that names nobody records the authenticated caller, as a pause does");
    }

    /// <summary>
    /// The refusal on the wire: problem details naming the operation, the scheduler and the level, without
    /// <c>Quartz-ExceptionType</c> — a rule said no — and logged once as <c>9009</c> with the user.
    /// </summary>
    [Test]
    public async Task TheRefusalNamesTheOperationAndIsLoggedWithTheUser()
    {
        Start(RoleAuthenticationExtensions.OperatorRolesPolicy);

        using HttpClient client = ClientFor(RoleAuthenticationExtensions.Operator);
        using HttpResponseMessage response = await client.DeleteAsync(Scheduler + "/jobs/reports/nightly");
        string body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        using JsonDocument problem = JsonDocument.Parse(body);
        problem.RootElement.GetProperty("detail").GetString().Should().Be("Not authorized for DeleteJob on scheduler " + TestData.SchedulerName + ": it needs Administer");
        problem.RootElement.TryGetProperty(HttpApiConstants.ProblemDetailsExceptionType, out _).Should().BeFalse();

        RecordedLogEntry entry = logs.WithEventId(RefusedEventId).Should().ContainSingle().Which;
        entry.Level.Should().Be(LogLevel.Warning);
        entry.Properties["User"].Should().Be(RoleAuthenticationExtensions.Operator + "-user");
        entry.Properties["Operation"].Should().Be("DeleteJob");
        entry.Properties["Access"].Should().Be("Administer");
        logs.WithEventId(9005).Should().BeEmpty("the refusal is logged once, as the caller's");
        A.CallTo(() => scheduler.DeleteJob(A<JobKey>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    /// <summary>
    /// The refusal comes before the scheduler is looked up, so a viewer cannot tell which schedulers exist
    /// by which change they are refused.
    /// </summary>
    [Test]
    public async Task TheRefusalComesBeforeTheSchedulerIsLookedUp()
    {
        Start(RoleAuthenticationExtensions.OperatorRolesPolicy);

        (await Post("schedulers/no-such-scheduler/pause-all", RoleAuthenticationExtensions.Viewer, body: null))
            .Should().Be(HttpStatusCode.Forbidden, "a 404 here would say the scheduler does not exist");
    }

    /// <summary>
    /// <see cref="SchedulerRoles.Operations" /> moves an operation to the other level, for both surfaces.
    /// </summary>
    [Test]
    public async Task AnOverrideMovesAnOperation()
    {
        Start(RoleAuthenticationExtensions.OperatorRolesPolicy, configureRoles: roles =>
        {
            roles.Operations["DeleteCalendar"] = SchedulerAccess.Operate;
            roles.Operations["interruptjob"] = SchedulerAccess.Administer;
        });

        using (new AssertionScope())
        {
            (await Send(SchedulerRoutes.DeleteCalendar, RoleAuthenticationExtensions.Operator)).Should().NotBe(HttpStatusCode.Forbidden,
                "the override lets operators maintain calendars");
            (await Send(SchedulerRoutes.InterruptJob, RoleAuthenticationExtensions.Operator)).Should().Be(HttpStatusCode.Forbidden,
                "the override keeps interrupting to administrators, and its name is read ignoring case");
            (await Send(SchedulerRoutes.InterruptJob, RoleAuthenticationExtensions.Administrator)).Should().NotBe(HttpStatusCode.Forbidden);
        }
    }

    /// <summary>
    /// <see cref="QuartzHttpApiOptions.ReadOnly" /> stays the ceiling over every role.
    /// </summary>
    [Test]
    public async Task ReadOnlyIsTheCeilingOverEveryRole()
    {
        Start(RoleAuthenticationExtensions.OperatorRolesPolicy, readOnly: true);

        using HttpClient client = ClientFor(RoleAuthenticationExtensions.Administrator);
        using HttpResponseMessage response = await client.PostAsync(Scheduler + "/pause-all", content: null);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await response.Content.ReadAsStringAsync()).Should().Contain(ForbiddenException.ReadOnlyDetail);
    }

    private const string Secret = "hunter2";

    private static readonly WireRoute[] JobDataReads =
    [
        SchedulerRoutes.GetJobDetails,
        SchedulerRoutes.FetchJobs,
        SchedulerRoutes.GetTrigger,
        SchedulerRoutes.FetchTriggers,
        SchedulerRoutes.GetJobTriggers,
        SchedulerRoutes.GetExecution,
    ];

    /// <summary>
    /// Who may write job data reads it, and nobody else does: each of the six reads that answer job data gives the
    /// real value to an administrator of an API that is not read-only, and to every caller where no policy tells them
    /// apart (#4321).
    /// </summary>
    [TestCase(RoleAuthenticationExtensions.OperatorRolesPolicy, RoleAuthenticationExtensions.Viewer, false, true)]
    [TestCase(RoleAuthenticationExtensions.OperatorRolesPolicy, RoleAuthenticationExtensions.Operator, false, true)]
    [TestCase(RoleAuthenticationExtensions.OperatorRolesPolicy, RoleAuthenticationExtensions.Administrator, false, false)]
    [TestCase(RoleAuthenticationExtensions.OperatorRolesPolicy, RoleAuthenticationExtensions.Administrator, true, true)]
    [TestCase(null, null, false, false)]
    [TestCase(null, null, true, true)]
    public async Task AMaskedValueIsGivenOnlyToWhoMayWriteIt(string? policy, string? role, bool readOnly, bool masked)
    {
        Start(policy, readOnly, maskedKeys: ["*password*"]);
        (IJobDetail job, ITrigger trigger) = await HoldASecret();

        using (new AssertionScope())
        {
            foreach (WireRoute route in JobDataReads)
            {
                Dictionary<string, string?> data = await ReadData(route, role);
                data["dbPassword"].Should().Be(masked ? JobDataMask.MaskedText : Secret, "{0} answers it", route.Name);
                data["region"].Should().Be("eu", "{0} answers a key that matches no pattern as it is", route.Name);
            }
        }

        job.JobDataMap.GetString("dbPassword").Should().Be(Secret, "what the scheduler holds is copied, never masked");
        trigger.JobDataMap.GetString("dbPassword").Should().Be(Secret, "what the scheduler holds is copied, never masked");
        logs.WithEventId(RefusedEventId).Should().BeEmpty("a masked answer is an answer, not a refused operation");
    }

    /// <summary>
    /// With nothing to mask the answer is what it was, and the policy is asked once per read, as before.
    /// </summary>
    [Test]
    public async Task WithNoMaskedKeysThePolicyIsAskedNothingExtra()
    {
        RecordingAuthorizationHandler asked = new();
        Start(RoleAuthenticationExtensions.OperatorRolesPolicy, recorder: asked);
        await HoldASecret();

        foreach (WireRoute route in JobDataReads)
        {
            asked.Resources.Clear();

            (await ReadData(route, RoleAuthenticationExtensions.Viewer))["dbPassword"].Should().Be(Secret);

            asked.Resources.Should().ContainSingle("{0} is asked about once, at its own level", route.Name)
                .Which.Access.Should().Be(SchedulerAccess.View);
        }
    }

    /// <summary>
    /// The question for the mask is the read's own operation at Administer, which no override of an operation moves.
    /// </summary>
    [Test]
    public async Task AnOverriddenOperationDoesNotUnmask()
    {
        RecordingAuthorizationHandler asked = new();
        Start(
            RoleAuthenticationExtensions.OperatorRolesPolicy,
            configureRoles: roles => roles.Operations["RescheduleJob"] = SchedulerAccess.Operate,
            maskedKeys: ["*password*"],
            recorder: asked);
        await HoldASecret();

        (await ReadData(SchedulerRoutes.GetTrigger, RoleAuthenticationExtensions.Operator))["dbPassword"].Should().Be(JobDataMask.MaskedText);

        asked.Resources.Should().BeEquivalentTo(
        [
            new SchedulerResource(TestData.SchedulerName) { Operation = "GetTrigger", Access = SchedulerAccess.View },
            new SchedulerResource(TestData.SchedulerName) { Operation = "GetTrigger", Access = SchedulerAccess.Administer },
        ]);
    }

    /// <summary>
    /// An operator who may reschedule is given the trigger masked. Sent back as it was read, it would replace the value
    /// with the mask, so it is refused.
    /// </summary>
    [Test]
    public async Task AMaskedTriggerSentBackDoesNotReplaceTheValue()
    {
        Start(
            RoleAuthenticationExtensions.OperatorRolesPolicy,
            configureRoles: roles => roles.Operations["RescheduleJob"] = SchedulerAccess.Operate,
            maskedKeys: ["*password*"]);
        (_, ITrigger held) = await HoldASecret();
        using HttpClient client = ClientFor(RoleAuthenticationExtensions.Operator);
        await using HttpScheduler http = new(TestData.SchedulerName, client);

        ITrigger read = (await http.GetTrigger(held.Key))!;
        Func<Task> sendBack = async () => await http.RescheduleJob(held.Key, read);

        (await sendBack.Should().ThrowAsync<SchedulerException>()).WithMessage("*'dbPassword'*stands for a value that was hidden*");
        A.CallTo(() => scheduler.RescheduleJob(A<TriggerKey>._, A<ITrigger>._, A<CancellationToken>._)).MustNotHaveHappened();
    }

    /// <summary>
    /// Every write that carries job data refuses the mask, whoever sends it.
    /// </summary>
    [Test]
    public async Task EveryWriteOfJobDataRefusesTheMask()
    {
        Start(policy: null, maskedKeys: ["*password*"]);
        IJobDetail job = JobBuilder.Create<DummyJob>().WithIdentity("nightly", "reports").StoreDurably().Build();
        IJobDetail maskedJob = JobBuilder.Create<DummyJob>().WithIdentity("nightly", "reports").StoreDurably()
            .UsingJobData("dbPassword", JobDataMask.MaskedText).Build();
        ITrigger maskedTrigger = TriggerBuilder.Create().WithIdentity("nightly", "reports").ForJob(job)
            .UsingJobData("dbPassword", JobDataMask.MaskedText).Build();
        ITrigger trigger = TriggerBuilder.Create().WithIdentity("nightly", "reports").ForJob(job).Build();
        Dictionary<IJobDetail, IReadOnlyCollection<ITrigger>> maskedJobs = new() { [maskedJob] = [trigger] };
        Dictionary<IJobDetail, IReadOnlyCollection<ITrigger>> maskedTriggers = new() { [job] = [maskedTrigger] };

        using HttpClient client = ClientFor(role: null);
        await using HttpScheduler http = new(TestData.SchedulerName, client);
        (WireRoute Route, Func<Task> Write)[] writes =
        [
            (SchedulerRoutes.AddJob, async () => await http.AddJob(maskedJob)),
            (SchedulerRoutes.TriggerJob, async () => await http.TriggerJob(job.Key, maskedJob.JobDataMap)),
            (SchedulerRoutes.ScheduleJob, async () => await http.ScheduleJob(maskedTrigger)),
            (SchedulerRoutes.ScheduleJob, async () => await http.ScheduleJob(maskedJob, trigger)),
            (SchedulerRoutes.ScheduleJobs, async () => await http.ScheduleJobs(maskedJobs)),
            (SchedulerRoutes.ScheduleJobs, async () => await http.ScheduleJobs(maskedTriggers)),
            (SchedulerRoutes.RescheduleJob, async () => await http.RescheduleJob(maskedTrigger.Key, maskedTrigger)),
            (SchedulerRoutes.UpdateTriggerDetails, async () => await http.UpdateTriggerDetails(maskedTrigger.Key, new TriggerDetailsUpdate().WithJobDataMap(maskedTrigger.JobDataMap))),
        ];

        writes.Select(write => write.Route).Distinct().Should().Equal(SchedulerRoutes.JobDataWriters, "each route that carries job data needs the guard");
        foreach ((WireRoute route, Func<Task> write) in writes)
        {
            (await write.Should().ThrowAsync<SchedulerException>("{0} carries job data", route.Name)).WithMessage("*'dbPassword'*stands for a value that was hidden*");
        }

        Fake.GetCalls(scheduler).Select(call => call.Method.Name)
            .Should().NotIntersectWith(SchedulerRoutes.JobDataWriters.Select(route => route.Name), "nothing was written");
    }

    /// <summary>
    /// A recorded input is one JSON text, in which only the property that matches is hidden.
    /// </summary>
    [Test]
    public async Task ARecordedInputHidesOnlyThePropertyThatMatches()
    {
        Start(RoleAuthenticationExtensions.OperatorRolesPolicy, maskedKeys: ["password"]);
        await HoldASecret(input: "{\"user\":\"a\",\"db\":{\"password\":\"x\"}}");

        using JsonDocument body = JsonDocument.Parse(await ReadBody(SchedulerRoutes.GetExecution, RoleAuthenticationExtensions.Viewer));

        body.RootElement.GetProperty("input").GetString().Should().Be("{\"user\":\"a\",\"db\":{\"password\":\"••••••\"}}");
    }

    /// <summary>
    /// A blank pattern matches no key, so whoever wrote it believes a value is hidden that is not.
    /// </summary>
    [TestCase("")]
    [TestCase("  ")]
    public void ABlankPatternIsRefusedAtStartup(string pattern)
    {
        Action start = () => Start(policy: null, maskedKeys: ["*password*", pattern]);

        start.Should().Throw<OptionsValidationException>().WithMessage("MaskedJobDataKeys has a blank pattern, which hides nothing");
    }

    /// <summary>
    /// Has the scheduler answer a job and a trigger with a secret in their data, and its history a run with the same
    /// in its input.
    /// </summary>
    private async Task<(IJobDetail Job, ITrigger Trigger)> HoldASecret(string? input = null)
    {
        IJobDetail job = JobBuilder.Create<DummyJob>().WithIdentity("nightly", "reports")
            .UsingJobData("dbPassword", Secret).UsingJobData("region", "eu").Build();
        ITrigger trigger = TriggerBuilder.Create().WithIdentity("nightly", "reports").ForJob(job)
            .UsingJobData("dbPassword", Secret).UsingJobData("region", "eu").Build();

        A.CallTo(() => scheduler.GetJobDetail(A<JobKey>._, A<CancellationToken>._)).Returns(job);
        A.CallTo(() => scheduler.GetJobDetails(A<IReadOnlyCollection<JobKey>>._, A<CancellationToken>._)).Returns([job]);
        A.CallTo(() => scheduler.GetTrigger(A<TriggerKey>._, A<CancellationToken>._)).Returns(trigger);
        A.CallTo(() => scheduler.GetTriggers(A<IReadOnlyCollection<TriggerKey>>._, A<CancellationToken>._)).Returns([trigger]);
        A.CallTo(() => scheduler.QueryTriggers(A<TriggerQuery>._, A<CancellationToken>._)).Returns(new PagedResult<TriggerHeader>(
            [
                new TriggerHeader(trigger.Key, job.Key, Description: null, "SIMPLE", TriggerState.Normal,
                    DateTimeOffset.UnixEpoch, EndTimeUtc: null, NextFireTimeUtc: null, PreviousFireTimeUtc: null, CalendarName: null,
                    Priority: 5, ExecutionGroup: null, RetryPolicy: null, RetryAttempt: 0)
            ],
            HasMore: false,
            TotalCount: null));

        await application.Services.GetRequiredService<IExecutionHistoryStore>().AddExecution(new ExecutionHistoryEntry(
            SchedulerName: TestData.SchedulerName,
            SchedulerInstanceId: "node-a",
            JobGroup: "reports",
            JobName: "nightly",
            TriggerGroup: "reports",
            TriggerName: "nightly",
            FiredAtUtc: TimeProvider.System.GetUtcNow(),
            Duration: TimeSpan.FromMilliseconds(5),
            Succeeded: true,
            ExceptionMessage: null)
        {
            EntryId = "run-1",
            Input = input ?? $$"""{"dbPassword":"{{Secret}}","region":"eu"}""",
        });

        return (job, trigger);
    }

    /// <summary>The job data <paramref name="route" /> answers: a map's entries, or a recorded input's properties.</summary>
    private async Task<Dictionary<string, string?>> ReadData(WireRoute route, string? role)
    {
        using JsonDocument body = JsonDocument.Parse(await ReadBody(route, role));
        JsonElement item = body.RootElement.ValueKind == JsonValueKind.Array ? body.RootElement.EnumerateArray().Single() : body.RootElement;

        return route == SchedulerRoutes.GetExecution
            ? JsonSerializer.Deserialize<Dictionary<string, string?>>(item.GetProperty("input").GetString()!)!
            : item.GetProperty("jobDataMap").Deserialize<Dictionary<string, string?>>()!;
    }

    private async Task<string> ReadBody(WireRoute route, string? role)
    {
        string[] values = route.Parameters.Select(parameter => parameter switch
        {
            "schedulerName" => TestData.SchedulerName,
            "entryId" => "run-1",
            "jobGroup" or "triggerGroup" => "reports",
            _ => "nightly",
        }).ToArray();

        using HttpRequestMessage request = new(new HttpMethod(route.Method), route.For(values).Path);
        if (route.Method == "POST")
        {
            request.Content = new StringContent("""[{"name":"nightly","group":"reports"}]""", Encoding.UTF8, "application/json");
        }

        using HttpClient client = ClientFor(role);
        using HttpResponseMessage response = await client.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return body;
    }

    /// <summary>Records what every policy is asked, and decides nothing.</summary>
    private sealed class RecordingAuthorizationHandler : IAuthorizationHandler
    {
        public List<SchedulerResource> Resources { get; } = [];

        public Task HandleAsync(AuthorizationHandlerContext context)
        {
            if (context.Resource is SchedulerResource resource)
            {
                lock (Resources)
                {
                    Resources.Add(resource);
                }
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// The routes swept: every route of the table but the event stream, which answers a caller it lets
    /// through with a stream that does not end.
    /// </summary>
    private static IEnumerable<WireRoute> SweptRoutes() => SchedulerRoutes.All.Where(route => route != SchedulerRoutes.StreamEvents);

    private async Task<HttpStatusCode> Send(WireRoute route, string? role)
    {
        string[] values = route.Parameters.Select(ValueOf).ToArray();
        using HttpRequestMessage request = new(new HttpMethod(route.Method), route.For(values).Path);
        if (route.Method != "GET")
        {
            request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        }

        using HttpClient client = ClientFor(role);
        using HttpResponseMessage response = await client.SendAsync(request);
        return response.StatusCode;

        static string ValueOf(string parameter) => parameter switch
        {
            "schedulerName" => TestData.SchedulerName,
            "jobGroup" or "triggerGroup" => "reports",
            "jobName" or "triggerName" => "nightly",
            "calendarName" => "holidays",
            _ => "1",
        };
    }

    private async Task<HttpStatusCode> Post(string url, string role, string? body)
    {
        using HttpClient client = ClientFor(role);
        using StringContent? content = body is null ? null : new StringContent(body, Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await client.PostAsync(url, content);
        return response.StatusCode;
    }

    private async Task<List<string>> ListedFor(string role)
    {
        using HttpClient client = ClientFor(role);
        string body = await client.GetStringAsync("schedulers");
        SchedulerHeaderDto[] listed = JsonSerializer.Deserialize<SchedulerHeaderDto[]>(
            body, new JsonSerializerOptions(JsonSerializerDefaults.Web).ConfigureWireFormat(new SystemTextJsonSerializerRegistry()))!;
        return listed.Select(header => header.Name).ToList();
    }

    private HttpClient ClientFor(string? role)
    {
        HttpClient client = application.CreateClient();
        if (role is not null)
        {
            client.DefaultRequestHeaders.Add(RoleAuthenticationHandler.RoleHeaderName, role);
        }

        return client;
    }

    private void Start(
        string? policy,
        bool readOnly = false,
        Action<SchedulerRoles>? configureRoles = null,
        string[]? maskedKeys = null,
        IAuthorizationHandler? recorder = null)
    {
        TestContentRoot.Apply();

        WebApplicationFactory<Program> root = new();
        factories.Add(root);

        application = root.WithWebHostBuilder(builder =>
        {
            builder.ConfigureLogging(logging => logging.AddProvider(logs));
            builder.ConfigureServices(services =>
            {
                services.AddRoleAuthorization(configureRoles);
                if (recorder is not null)
                {
                    services.AddSingleton(recorder);
                }

                services.AddQuartzHttpApi(options =>
                {
                    options.OperationAuthorizationPolicy = policy;
                    options.ReadOnly = readOnly;
                    options.MaskedJobDataKeys.AddRange(maskedKeys ?? []);
                });
            });
        });
        factories.Add(application);

        scheduler = A.Fake<IScheduler>();
        A.CallTo(() => scheduler.SchedulerName).Returns(TestData.SchedulerName);

        ISchedulerRepository repository = application.Services.GetRequiredService<ISchedulerRepository>();
        foreach (IScheduler bound in repository.LookupAll())
        {
            repository.Remove(bound.SchedulerName);
        }

        repository.Bind(scheduler);
    }
}
