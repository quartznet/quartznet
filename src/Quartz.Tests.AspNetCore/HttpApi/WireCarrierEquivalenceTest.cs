using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;

using AwesomeAssertions.Execution;

using FakeItEasy;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

using Quartz.AspNetCore;
using Quartz.Extensibility;
using Quartz.HttpApiContract;
using Quartz.Impl;
using Quartz.Serialization.SystemTextJson;
using Quartz.Tests.AspNetCore.Support;

namespace Quartz.Tests.AspNetCore.HttpApi;

/// <summary>
/// Holds the readers of the operation catalogue's route table to one another: the endpoints the HTTP
/// API maps, the requests <see cref="HttpScheduler" /> sends, and the catalogue's own routing, which a
/// carrier that is not ASP.NET Core dispatches with.
/// </summary>
/// <remarks>
/// <para>
/// Two hand-maintained mappings of one contract drift, and nothing notices — the HTTP-backed dashboard
/// client 4.0 deleted did it twice. The catalogue makes the mapping one table; this is what keeps every
/// reader on it. A member of <see cref="IScheduler" /> that <see cref="HttpScheduler" /> implements without
/// a row below fails, and so does a route no client sends that nobody has said is for someone else.
/// </para>
/// <para>
/// Every request goes to a live host, so "the server serves it" means ASP.NET Core routed the path the
/// client built to the endpoint the catalogue names, bound what it carried, and answered with a success.
/// </para>
/// </remarks>
public sealed class WireCarrierEquivalenceTest
{
    /// <summary>
    /// The names the sweep puts in paths. They carry spaces, so the catalogue's reading of a path is held to
    /// ASP.NET Core's on values that are not plain words.
    /// </summary>
    private static readonly Names Plain = new(
        new JobKey("nightly export", "reports"),
        new TriggerKey("at midnight", "reports"),
        Calendar: "holidays",
        Group: "night shift",
        FireInstanceId: "fire-1");

    private static readonly PauseDetails Why = new() { Reason = "maintenance window", RequestedBy = "ops@example.com" };

    private WebApplicationFactory<Program> root = null!;
    private WebApplicationFactory<Program> host = null!;
    private HttpClient httpClient = null!;
    private ServedRequests served = null!;
    private RecordingTransport transport = null!;
    private HttpScheduler scheduler = null!;
    private IScheduler answering = null!;

    [SetUp]
    public void SetUp()
    {
        TestContentRoot.Apply();

        served = new ServedRequests();
        root = new WebApplicationFactory<Program>();
        host = root.WithWebHostBuilder(builder => builder.ConfigureServices(
            services => services.AddSingleton<IStartupFilter>(served)));

        ISchedulerRepository repository = host.Services.GetRequiredService<ISchedulerRepository>();
        foreach (IScheduler bound in repository.LookupAll())
        {
            repository.Remove(bound.SchedulerName);
        }

        answering = AnsweringScheduler();
        repository.Bind(new LogAnsweringScheduler(answering));

        httpClient = host.CreateClient();
        transport = new RecordingTransport(new HttpWireTransport(httpClient));
        scheduler = new HttpScheduler(TestData.SchedulerName, transport, jsonSerializerOptions: null, serializerRegistry: null);
    }

    [TearDown]
    public async Task TearDown()
    {
        await scheduler.DisposeAsync();
        await answering.DisposeAsync();
        httpClient.Dispose();
        await host.DisposeAsync();
        await root.DisposeAsync();
    }

    /// <summary>
    /// The server maps exactly the catalogue's routes, each at its template, with its method and under its
    /// name.
    /// </summary>
    /// <remarks>
    /// Under an API path of its own, so the template is seen to be relative to wherever the API is mapped.
    /// The name is the endpoint's OpenAPI operation id and the word the mutation audit logs, so it is as
    /// much the contract as the path is.
    /// </remarks>
    [Test]
    public async Task EveryRouteOfTheCatalogueIsMappedAsItSaysAndNothingElseIs()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddQuartz();
        builder.Services.AddQuartzHttpApi();
        await using WebApplication app = builder.Build();
        app.MapQuartzHttpApi("/quartz-api").AllowAnonymous();

        List<string> mapped = ((IEndpointRouteBuilder) app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.Metadata.GetMetadata<QuartzEndpointMarker>() is not null)
            .Select(endpoint => Describe(
                endpoint.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName,
                string.Join(",", endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []),
                endpoint.RoutePattern.RawText))
            .ToList();

        List<string> catalogued = SchedulerRoutes.All
            .Select(route => Describe(route.Name, route.Method, "/quartz-api/" + route.Template))
            .ToList();

        mapped.Should().BeEquivalentTo(catalogued,
            "every endpoint the API maps is a route of the catalogue, at the catalogue's template, with its method and under its name");

        static string Describe(string? name, string methods, string? pattern) => $"{name}: {methods} {pattern}";
    }

    /// <summary>
    /// Every <see cref="IScheduler" /> member <see cref="HttpScheduler" /> answers over the wire sends a
    /// request built from a catalogue route, which the server routes to the endpoint of that route's name
    /// and the catalogue routes back to the same route with the same values.
    /// </summary>
    [Test]
    public async Task EveryMemberHttpSchedulerImplementsSendsACatalogueRouteTheServerServesUnderItsName()
    {
        Dictionary<string, Row> rows = OverTheWire(Plain);

        List<string> implemented = ImplementedMembers()
            .Select(Signature)
            .Where(signature => !NotOverTheWire.ContainsKey(signature))
            .ToList();

        implemented.Should().BeEquivalentTo(rows.Keys,
            "every IScheduler member HttpScheduler implements needs a row, so a member added without one fails here rather than going unchecked");

        HashSet<WireRoute> sent = [];
        using (new AssertionScope())
        {
            foreach ((string signature, Row row) in rows)
            {
                transport.Sent.Clear();
                served.Clear();

                // An assertion rather than an abort, so one member answered wrongly still lets the rest of
                // the table be checked.
                Func<Task> call = () => row.Invoke(scheduler);
                await call.Should().NotThrowAsync($"{signature} is answered with a success by the endpoint its route names");

                transport.Sent.Select(request => request.Route).Should().Equal(row.Routes,
                    $"{signature} is answered by the catalogue's {string.Join(" then ", row.Routes.Select(route => route.Name))}");
                served.Requests.Should().HaveSameCount(transport.Sent, $"every request {signature} sent reached the host");

                for (int i = 0; i < Math.Min(transport.Sent.Count, served.Requests.Count); i++)
                {
                    WireRequest request = transport.Sent[i];
                    Served answer = served.Requests[i];
                    sent.Add(request.Route);

                    answer.EndpointName.Should().Be(request.Route.Name,
                        $"{signature} sent {request.Route}, which the server has to route to the endpoint the catalogue names");
                    answer.Method.Should().Be(request.Route.Method, $"{signature} sends the route's own method");
                    answer.Status.Should().BeInRange(200, 299,
                        $"the endpoint {request.Route.Name} accepts what {signature} sends and answers it");

                    (WireRoute Route, Dictionary<string, string> Values)? match = SchedulerRoutes.Match(request.Route.Method, request.Path);
                    match.Should().NotBeNull($"the catalogue routes {request.Route.Method} {request.Path} as the server does");
                    if (match is { } matched)
                    {
                        matched.Route.Should().BeSameAs(request.Route,
                            $"the catalogue routes the path {signature} built back to the route it was built from");
                        matched.Values.Should().BeEquivalentTo(answer.RouteValues,
                            $"the catalogue reads the values out of the path {signature} built exactly as ASP.NET Core does");
                    }
                }
            }
        }

        SchedulerRoutes.All.Except(sent).Select(route => route.Name).Should().BeEquivalentTo(ServedToOtherClients.Keys,
            "a route HttpScheduler never sends is one that another client reads, and says which");
    }

    /// <summary>
    /// The same sweep through a gateway (#4218): an application that fronts this host as target <c>w1</c> and
    /// maps the API over it, driven by an <see cref="HttpScheduler" /> built from the key the gateway lists.
    /// Every member is answered with a success, and every route it sends reaches this host's endpoint of the
    /// same name, through the gateway's own handler and the <c>HttpScheduler</c> it reaches the target with.
    /// </summary>
    [Test]
    public async Task EveryMemberHttpSchedulerImplementsIsAnsweredThroughAGatewayTarget()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddQuartzHttpClient(options =>
        {
            options.SchedulerName = TestData.SchedulerName;
            options.Target = "w1";
            options.CreateHttpClient = _ => httpClient;
        });
        builder.Services.AddQuartzHttpApi();
        await using WebApplication gateway = builder.Build();
        gateway.MapQuartzHttpApi("/quartz-api").AllowAnonymous();
        await gateway.StartAsync();

        using HttpClient toGateway = gateway.GetTestClient();
        toGateway.BaseAddress = new Uri(toGateway.BaseAddress!, "quartz-api/");
        await using HttpScheduler throughGateway = new(new SchedulerRef(TestData.SchedulerName, "w1"), toGateway);

        using (new AssertionScope())
        {
            foreach ((string signature, Row row) in OverTheWire(Plain))
            {
                served.Clear();

                Func<Task> call = () => row.Invoke(throughGateway);
                await call.Should().NotThrowAsync($"{signature} is answered with a success through the gateway");

                List<string?> reached = served.Requests.Select(request => request.EndpointName).ToList();
                if (ReExpressedThroughAGateway.TryGetValue(signature, out string[]? instead))
                {
                    reached.Should().Contain(instead, $"{signature} is answered at the gateway over the target's {string.Join(" and ", instead)}");
                }
                else
                {
                    reached.Should().Contain(row.Routes.Select(route => route.Name),
                        $"{signature} reaches the target's endpoint for {string.Join(" and ", row.Routes.Select(route => route.Name))} through the gateway");
                }
                served.Requests.Should().OnlyContain(request => request.Status >= 200 && request.Status <= 299,
                    $"the target accepts what the gateway sends on for {signature}");
            }
        }
    }

    /// <summary>
    /// The third reader of the table: the dashboard agent's carrier answers every route the catalogue
    /// holds but the event stream, which goes up its connection as a stream rather than as a request.
    /// </summary>
    [Test]
    public void EveryRouteOfTheCatalogueHasAnAgentHandler()
    {
        List<string> served = AgentCarrier.ServedRoutes.Select(route => route.Name).ToList();
        List<string> catalogued = SchedulerRoutes.All.Select(route => route.Name).ToList();

        served.Should().BeEquivalentTo(catalogued.Except([SchedulerRoutes.StreamEvents.Name]),
            "a route added to the catalogue without a carrier entry would be answered 404 by every agent, silently");
        AgentCarrier.RouteNames.Should().BeEquivalentTo(served, "the registration states exactly what the carrier serves");
    }

    /// <summary>
    /// The same sweep, with the application's <see cref="IOperatorActionAuditor" /> registered (#4505): every
    /// mutating route a member sends asks the auditor once, as the route, and tells it once how it ended; no read
    /// asks it. Every mutating route of the catalogue is sent by some member.
    /// </summary>
    [Test]
    public async Task EveryMutatingRouteIsAuthorizedAndRecordedOnceByTheApplicationsAudit()
    {
        RecordingAuditor auditor = new();
        await using WebApplicationFactory<Program> audited = root.WithWebHostBuilder(builder => builder.ConfigureServices(
            services => services.AddSingleton<IOperatorActionAuditor>(auditor)));

        ISchedulerRepository repository = audited.Services.GetRequiredService<ISchedulerRepository>();
        foreach (IScheduler bound in repository.LookupAll())
        {
            repository.Remove(bound.SchedulerName);
        }

        repository.Bind(new LogAnsweringScheduler(answering));

        using HttpClient client = audited.CreateClient();
        await using HttpScheduler through = new(TestData.SchedulerName, new HttpWireTransport(client), jsonSerializerOptions: null, serializerRegistry: null);

        HashSet<string> covered = [];
        using (new AssertionScope())
        {
            foreach ((string signature, Row row) in OverTheWire(Plain))
            {
                auditor.Clear();

                Func<Task> call = () => row.Invoke(through);
                await call.Should().NotThrowAsync($"{signature} is answered with a success with an auditor that allows it");

                List<string> changes = row.Routes.Where(static route => route.Mutates).Select(static route => route.Name).ToList();
                covered.UnionWith(changes);

                auditor.Asked.Select(static action => action.Operation).Should().Equal(changes,
                    $"{signature} sends {(changes.Count == 0 ? "only reads, which never reach an auditor" : string.Join(" then ", changes))}");
                auditor.Asked.Should().OnlyContain(action => action.Channel == OperatorChannel.HttpApi && action.SchedulerName == TestData.SchedulerName);
                auditor.Recorded.Select(static record => record.Action.Operation).Should().Equal(changes, $"each change {signature} sends is recorded once");
                auditor.Recorded.Should().OnlyContain(
                    static record => record.Outcome.Result == OperatorActionResult.Done || record.Outcome.Result == OperatorActionResult.NotApplied,
                    $"the host answered every change {signature} sends");
            }
        }

        covered.Should().BeEquivalentTo(SchedulerRoutes.All.Where(static route => route.Mutates).Select(static route => route.Name),
            "every mutating route of the catalogue reaches the application's audit");
    }

    /// <summary>
    /// The same sweep as the HTTP one, through an in-memory <see cref="AgentCarrier" /> rather than a
    /// host: every member <see cref="HttpScheduler" /> implements is answered with a success by the
    /// carrier's entry for the route it sends.
    /// </summary>
    /// <remarks>
    /// What this holds the carrier to is the binding: a route whose entry read the wrong query parameter
    /// or the wrong body shape would answer <c>400</c> here. The transport is the carrier itself, so
    /// nothing about SignalR is in the way.
    /// </remarks>
    [Test]
    public async Task EveryMemberHttpSchedulerImplementsIsAnsweredWithASuccessByTheAgentCarrier()
    {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddQuartzExecutionHistory();
        services.AddSingleton<SystemTextJsonSerializerRegistry>();
        await using ServiceProvider provider = services.BuildServiceProvider();

        AgentCarrier carrier = new(
            new LogAnsweringScheduler(AnsweringScheduler()),
            provider,
            new DashboardAgentOptions { IsJobTypeAllowed = _ => true },
            NullLogger.Instance);
        CarrierTransport inMemory = new(carrier);
        await using HttpScheduler overTheCarrier = new(TestData.SchedulerName, inMemory, jsonSerializerOptions: null, serializerRegistry: null);

        using (new AssertionScope())
        {
            foreach ((string signature, Row row) in OverTheWire(Plain))
            {
                inMemory.Answered.Clear();

                Func<Task> call = () => row.Invoke(overTheCarrier);
                await call.Should().NotThrowAsync($"{signature} is answered with a success by the agent carrier's entry for its route");

                inMemory.Answered.Select(answer => answer.Route).Should().Equal(row.Routes,
                    $"{signature} is answered by the catalogue's {string.Join(" then ", row.Routes.Select(route => route.Name))}");
                inMemory.Answered.Should().OnlyContain(answer => answer.Status >= 200 && answer.Status <= 299,
                    $"the carrier accepts what {signature} sends: " + string.Join(", ", inMemory.Answered.Select(answer => $"{answer.Route.Name} -> {answer.Status} {answer.Detail}")));
            }
        }
    }

    /// <summary>
    /// A history store that cannot read its rows is answered <c>501</c> by the agent carrier on every route that
    /// reads them, as the HTTP API answers it, and the HTTP-backed store raises that as
    /// <see cref="NotSupportedException" /> in the store's words.
    /// </summary>
    [Test]
    public async Task ARowReadTheStoreCannotAnswerIsNotServedByTheAgentCarrierAsByTheApi()
    {
        const string Refusal = "AcmeHistoryStore only records.";
        IExecutionHistoryStore recordsOnly = A.Fake<IExecutionHistoryStore>();
        A.CallTo(() => recordsOnly.QueryExecutions(A<ExecutionHistoryQuery>._, A<CancellationToken>._)).Throws(() => new NotSupportedException(Refusal));
        A.CallTo(() => recordsOnly.GetExecution(A<string>._, A<string>._, A<CancellationToken>._)).Throws(() => new NotSupportedException(Refusal));
        A.CallTo(() => recordsOnly.QueryMisfires(A<MisfireHistoryQuery>._, A<CancellationToken>._)).Throws(() => new NotSupportedException(Refusal));
        A.CallTo(() => recordsOnly.CountMisfires(A<string>._, A<DateTimeOffset>._, A<CancellationToken>._)).Throws(() => new NotSupportedException(Refusal));

        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton(recordsOnly);
        services.AddSingleton<SystemTextJsonSerializerRegistry>();
        await using ServiceProvider provider = services.BuildServiceProvider();

        AgentCarrier carrier = new(answering, provider, new DashboardAgentOptions(), NullLogger.Instance);
        CarrierTransport inMemory = new(carrier);
        HttpExecutionHistoryStore remote = new(TestData.SchedulerName, inMemory);

        Func<Task>[] reads =
        [
            async () => await remote.QueryExecutions(new ExecutionHistoryQuery { SchedulerName = TestData.SchedulerName }),
            async () => await remote.GetExecution(TestData.SchedulerName, "entry-1"),
            async () => await remote.QueryMisfires(new MisfireHistoryQuery { SchedulerName = TestData.SchedulerName }),
            async () => await remote.CountMisfires(TestData.SchedulerName, DateTimeOffset.UtcNow.AddHours(-1)),
        ];

        foreach (Func<Task> read in reads)
        {
            await read.Should().ThrowAsync<NotSupportedException>().WithMessage(Refusal);
        }

        inMemory.Answered.Select(answer => answer.Route).Should().Equal(
            [SchedulerRoutes.QueryExecutionHistory, SchedulerRoutes.GetExecution, SchedulerRoutes.QueryMisfireHistory, SchedulerRoutes.CountMisfires]);
        inMemory.Answered.Should().OnlyContain(answer => answer.Status == (int) HttpStatusCode.NotImplemented && answer.Detail == Refusal,
            string.Join(", ", inMemory.Answered.Select(answer => $"{answer.Route.Name} -> {answer.Status} {answer.Detail}")));
    }

    /// <summary>
    /// The same sweep with a character in every name and group that means something in a URL (#3917).
    /// Escaped, each arrives as written. A <c>/</c> cannot: every member that would put it in a path refuses
    /// before sending anything, and every member that carries its keys in the body still works.
    /// </summary>
    /// <remarks>
    /// The <c>%</c> is followed by two hex digits, so it reads as an escape sequence unless it is escaped
    /// itself. A <c>%</c> followed by anything else was already sent intact.
    /// </remarks>
    [TestCase("?")]
    [TestCase("#")]
    [TestCase("%41")]
    [TestCase("&")]
    [TestCase(" ")]
    [TestCase("/")]
    public async Task ANameWithACharacterThatMeansSomethingInAUrlReachesTheServerAsWritten(string character)
    {
        Names names = new(
            new JobKey($"nightly{character}export", $"re{character}ports"),
            new TriggerKey($"at{character}midnight", $"re{character}ports"),
            Calendar: $"holi{character}days",
            Group: $"re{character}ports",
            FireInstanceId: $"fire{character}1");

        Dictionary<string, string> written = names.InPaths();

        using (new AssertionScope())
        {
            foreach ((string signature, Row row) in OverTheWire(names))
            {
                transport.Sent.Clear();
                served.Clear();

                Func<Task> call = () => row.Invoke(scheduler);

                if (row.Routes.Any(route => route.Parameters.Any(parameter => written[parameter].Contains('/', StringComparison.Ordinal))))
                {
                    await call.Should().ThrowAsync<ArgumentException>().WithMessage("*cannot be sent in the path of*'/'*",
                        $"{signature} would put a '/' in a path, which the server would read as another name");
                    transport.Sent.Should().BeEmpty($"{signature} refuses before it sends anything");
                    continue;
                }

                await call.Should().NotThrowAsync($"{signature} is answered with a success by the endpoint its route names");
                served.Requests.Should().HaveSameCount(transport.Sent, $"every request {signature} sent reached the host");

                for (int i = 0; i < Math.Min(transport.Sent.Count, served.Requests.Count); i++)
                {
                    WireRequest request = transport.Sent[i];
                    Served answer = served.Requests[i];

                    answer.EndpointName.Should().Be(request.Route.Name, $"{signature} reaches the endpoint the catalogue names");
                    answer.Status.Should().BeInRange(200, 299, $"the endpoint {request.Route.Name} answers what {signature} sends");

                    foreach (string parameter in request.Route.Parameters)
                    {
                        answer.RouteValues.Should().Contain(parameter, written[parameter],
                            $"{signature} put {parameter} in the path escaped, and ASP.NET Core read it back as written");
                    }

                    SchedulerRoutes.Match(request.Route.Method, request.Path)?.Values.Should().BeEquivalentTo(answer.RouteValues,
                        $"the catalogue reads the escaped values out of the path {signature} built exactly as ASP.NET Core does");
                }
            }
        }
    }

    /// <summary>
    /// Why a <c>/</c> is refused rather than escaped: ASP.NET Core keeps <c>%2F</c> escaped and routing does
    /// not unescape a value, so the endpoint reads a name that was never written.
    /// </summary>
    [Test]
    public async Task AnEscapedSlashReachesTheEndpointStillEscaped()
    {
        using HttpResponseMessage response = await httpClient.GetAsync($"schedulers/{TestData.SchedulerName}/jobs/re%2Fports/nightly/exists");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        served.Requests.Should().ContainSingle().Which.RouteValues.Should().Contain("jobGroup", "re%2Fports",
            "a name spelled 're%2Fports' arrives the same way, so the server cannot tell the two apart");
    }

    /// <summary>
    /// A matcher's value travels in the query string, escaped, so a character that ends a parameter, a query
    /// or a value there reaches the scheduler as written. A <c>+</c> would otherwise arrive as a space, and
    /// a <c>%</c> before hex digits as the character they encode.
    /// </summary>
    [TestCase("&")]
    [TestCase("#")]
    [TestCase("+")]
    [TestCase("%41")]
    [TestCase(" ")]
    [TestCase("=")]
    public async Task AMatcherValueWithACharacterThatMeansSomethingInAQueryReachesTheSchedulerAsWritten(string character)
    {
        string value = $"night{character}shift";
        await scheduler.PauseJobGroups(GroupMatcher<JobKey>.GroupEquals(value));
        await scheduler.QueryTriggerGroups(new TriggerGroupQuery { Name = NameMatcher.NameStartsWith(value) });

        A.CallTo(() => answering.PauseJobGroups(
                A<GroupMatcher<JobKey>>.That.Matches(matcher => matcher.CompareToValue == value), A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => answering.QueryTriggerGroups(
                A<TriggerGroupQuery>.That.Matches(query => query.Name!.CompareToValue == value), A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    /// <summary>
    /// The members the table does not send: none of them makes a request, and the two that cannot be
    /// honoured over a wire say so.
    /// </summary>
    [Test]
    public void TheMembersThatAreNotOverTheWireSendNothing()
    {
        using (new AssertionScope())
        {
            scheduler.SchedulerName.Should().Be(TestData.SchedulerName);
            scheduler.TimeProvider.Should().BeSameAs(TimeProvider.System);

            Action context = () => _ = scheduler.Context;
            context.Should().Throw<NotSupportedException>();

            Action listenerManager = () => _ = scheduler.ListenerManager;
            listenerManager.Should().Throw<NotSupportedException>();
        }

        transport.Sent.Should().BeEmpty("these members answer from what the client holds, or refuse, and never ask the target");
    }

    /// <summary>
    /// A listing the catalogue refuses is answered exactly as a body the endpoint refuses: a <c>400</c>
    /// with the same problem-details members, under the exception name the wire has always used.
    /// </summary>
    /// <remarks>
    /// The catalogue cannot raise ASP.NET Core's <c>BadHttpRequestException</c> and raises its own; a client
    /// matching on <c>Quartz-ExceptionType</c> must not be able to tell which layer said no.
    /// </remarks>
    [Test]
    public async Task TheCatalogueRefusesAMalformedListingAsTheEndpointRefusesAMalformedBody()
    {
        using HttpResponseMessage fromCatalogue = await httpClient.GetAsync($"schedulers/{TestData.SchedulerName}/jobs?take=not-a-number");
        using StringContent invalidJob = new("""{"replace":true}""", Encoding.UTF8, "application/json");
        using HttpResponseMessage fromEndpoint = await httpClient.PostAsync($"schedulers/{TestData.SchedulerName}/jobs", invalidJob);

        using JsonDocument catalogueBody = JsonDocument.Parse(await fromCatalogue.Content.ReadAsStringAsync());
        using JsonDocument endpointBody = JsonDocument.Parse(await fromEndpoint.Content.ReadAsStringAsync());

        fromCatalogue.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        fromEndpoint.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        Members(catalogueBody).Should().Equal(Members(endpointBody), "the two refusals are one shape");
        catalogueBody.RootElement.GetProperty(HttpApiConstants.ProblemDetailsExceptionType).GetString()
            .Should().Be("BadHttpRequestException", "that is what the wire has always named a request the API refused");
        catalogueBody.RootElement.GetProperty("detail").GetString()
            .Should().Contain("take must be a number", "the refusal says what to fix");

        static List<string> Members(JsonDocument document) => document.RootElement.EnumerateObject().Select(property => property.Name).ToList();
    }

    // ---------------------------------------------------------------------------------------------

    /// <summary>
    /// A member's call, and the routes it is answered by, in the order it sends them.
    /// </summary>
    private sealed record Row(WireRoute[] Routes, Func<IScheduler, Task> Invoke);

    /// <summary>
    /// The names a row puts in paths: a job, a trigger, a calendar, the group the two group-paused reads
    /// name, and a fire instance.
    /// </summary>
    private sealed record Names(JobKey Job, TriggerKey Trigger, string Calendar, string Group, string FireInstanceId)
    {
        /// <summary>
        /// Each route parameter a row fills, with the name written into it. The group-paused reads fill a
        /// group parameter with <see cref="Group" />, so this holds for them only when it is the job's and the
        /// trigger's group as well.
        /// </summary>
        public Dictionary<string, string> InPaths() => new(StringComparer.Ordinal)
        {
            ["schedulerName"] = TestData.SchedulerName,
            ["jobGroup"] = Job.Group,
            ["jobName"] = Job.Name,
            ["triggerGroup"] = Trigger.Group,
            ["triggerName"] = Trigger.Name,
            ["calendarName"] = Calendar,
            ["fireInstanceId"] = FireInstanceId,
        };
    }

    /// <summary>
    /// One row per <see cref="IScheduler" /> member <see cref="HttpScheduler" /> implements and answers over
    /// the wire, keyed by its signature. A row that has two ways to send — a body or none, a limit or its
    /// clearing — sends both.
    /// </summary>
    /// <remarks>
    /// Every name a row puts in a path comes from <paramref name="names" />, so the same rows can be sent
    /// with names that are not plain words.
    /// </remarks>
    private static Dictionary<string, Row> OverTheWire(Names names) => new(StringComparer.Ordinal)
    {
        ["get_SchedulerInstanceId()"] = new([SchedulerRoutes.GetSchedulerDetails], s => Read(s.SchedulerInstanceId)),
        ["GetSchedulerInstanceId(CancellationToken)"] = new([SchedulerRoutes.GetSchedulerDetails], s => s.GetSchedulerInstanceId().AsTask()),
        ["get_Status()"] = new([SchedulerRoutes.GetSchedulerDetails], s => Read(s.Status)),
        ["GetStatus(CancellationToken)"] = new([SchedulerRoutes.GetSchedulerDetails], s => s.GetStatus().AsTask()),
        ["GetMetadata(CancellationToken)"] = new([SchedulerRoutes.GetSchedulerDetails], s => s.GetMetadata().AsTask()),
        ["QueryFireInstances(FireInstanceQuery, CancellationToken)"] = new([SchedulerRoutes.QueryFireInstances], s => s.QueryFireInstances(new FireInstanceQuery { State = null }).AsTask()),
        ["QueryClusterNodes(CancellationToken)"] = new([SchedulerRoutes.GetClusterNodes], s => s.QueryClusterNodes().AsTask()),

        ["Start(CancellationToken)"] = new([SchedulerRoutes.Start], s => s.Start().AsTask()),
        ["StartDelayed(TimeSpan, CancellationToken)"] = new([SchedulerRoutes.Start], s => s.StartDelayed(TimeSpan.FromSeconds(30)).AsTask()),
        ["Standby(CancellationToken)"] = new([SchedulerRoutes.Standby], s => s.Standby().AsTask()),
        ["Shutdown(Boolean, CancellationToken)"] = new([SchedulerRoutes.Shutdown], s => s.Shutdown(waitForJobsToComplete: true).AsTask()),
        ["Clear(CancellationToken)"] = new([SchedulerRoutes.Clear], s => s.Clear().AsTask()),
        ["PauseAll(CancellationToken)"] = new([SchedulerRoutes.PauseAll], s => s.PauseAll().AsTask()),
        ["PauseAllWith(PauseDetails, CancellationToken)"] = new([SchedulerRoutes.PauseAll], s => s.PauseAllWith(Why).AsTask()),
        ["ResumeAll(CancellationToken)"] = new([SchedulerRoutes.ResumeAll], s => s.ResumeAll().AsTask()),
        ["SetExecutionLimits(ExecutionLimits, CancellationToken)"] = new([SchedulerRoutes.SetExecutionLimits, SchedulerRoutes.ClearExecutionLimits], async s =>
        {
            await s.SetExecutionLimits(ExecutionLimitsBuilder.Create().ForGroup("imports", 2).Build());
            await s.SetExecutionLimits(null);
        }),
        ["GetExecutionLimits(CancellationToken)"] = new([SchedulerRoutes.GetExecutionLimits], s => s.GetExecutionLimits().AsTask()),

        ["ScheduleJob(IJobDetail, ITrigger, ScheduleJobOptions, CancellationToken)"] = new([SchedulerRoutes.ScheduleJob], s => s.ScheduleJob(TestData.JobDetail, TestData.Wire.SimpleTrigger).AsTask()),
        ["ScheduleJob(ITrigger, ScheduleJobOptions, CancellationToken)"] = new([SchedulerRoutes.ScheduleJob], s => s.ScheduleJob(TestData.Wire.SimpleTrigger).AsTask()),
        ["ScheduleTrigger(ITrigger, TriggerConflict, CancellationToken)"] = new([SchedulerRoutes.ScheduleJob], s => s.ScheduleTrigger(TestData.Wire.SimpleTrigger, TriggerConflict.Keep).AsTask()),
        ["ScheduleJobs(IReadOnlyDictionary<IJobDetail, IReadOnlyCollection<ITrigger>>, ScheduleJobOptions, CancellationToken)"] = new([SchedulerRoutes.ScheduleJobs], s => s.ScheduleJobs(
            new Dictionary<IJobDetail, IReadOnlyCollection<ITrigger>> { [TestData.JobDetail] = [TestData.Wire.SimpleTrigger] }).AsTask()),
        ["ScheduleJob(IJobDetail, IReadOnlyCollection<ITrigger>, ScheduleJobOptions, CancellationToken)"] = new([SchedulerRoutes.ScheduleJobs], s => s.ScheduleJob(TestData.JobDetail, [TestData.Wire.SimpleTrigger]).AsTask()),
        ["UnscheduleJob(TriggerKey, CancellationToken)"] = new([SchedulerRoutes.UnscheduleJob], s => s.UnscheduleJob(names.Trigger).AsTask()),
        ["UnscheduleJobs(IReadOnlyCollection<TriggerKey>, CancellationToken)"] = new([SchedulerRoutes.UnscheduleJobs], s => s.UnscheduleJobs([names.Trigger]).AsTask()),
        ["UnscheduleJobs(GroupMatcher<TriggerKey>, CancellationToken)"] = new([SchedulerRoutes.UnscheduleJobsByGroup], s => s.UnscheduleJobs(GroupMatcher<TriggerKey>.GroupEquals("group")).AsTask()),
        ["RescheduleJob(TriggerKey, ITrigger, CancellationToken)"] = new([SchedulerRoutes.RescheduleJob], s => s.RescheduleJob(names.Trigger, TestData.Wire.SimpleTrigger).AsTask()),
        // The host's version first: this fixture's host says 1.2.3, older than 4.11, which would ignore the options,
        // so the pause is kept in separate calls, here a state read that finds nothing paused (#4581). A 4.11 host is
        // sent the options with the reschedule: QuartzApiClientContractTest and HttpSchedulerReschedulePauseTest.
        ["RescheduleJobWith(TriggerKey, ITrigger, RescheduleJobOptions, CancellationToken)"] = new([SchedulerRoutes.GetSchedulerDetails, SchedulerRoutes.GetTriggerState, SchedulerRoutes.RescheduleJob], s => s.RescheduleJobWith(
            names.Trigger, TestData.Wire.SimpleTrigger, RescheduleJobOptions.KeepingPause).AsTask()),
        ["UpdateTriggerDetails(TriggerKey, TriggerDetailsUpdate, CancellationToken)"] = new([SchedulerRoutes.UpdateTriggerDetails], s => s.UpdateTriggerDetails(names.Trigger, new TriggerDetailsUpdate().WithPriority(3)).AsTask()),
        ["Backfill(TriggerKey, DateTimeOffset, DateTimeOffset, BackfillOptions, CancellationToken)"] = new([SchedulerRoutes.BackfillTrigger], s => ((IBackfillingScheduler) s).Backfill(
            names.Trigger, TestData.Wire.StartTime.AddDays(-1), TestData.Wire.StartTime.AddDays(180), new BackfillOptions { Spacing = TimeSpan.FromSeconds(30) }).AsTask()),

        ["AddJob(IJobDetail, AddJobOptions, CancellationToken)"] = new([SchedulerRoutes.AddJob], s => s.AddJob(TestData.JobDetail).AsTask()),
        ["DeleteJob(JobKey, CancellationToken)"] = new([SchedulerRoutes.DeleteJob], s => s.DeleteJob(names.Job).AsTask()),
        ["DeleteJobs(IReadOnlyCollection<JobKey>, CancellationToken)"] = new([SchedulerRoutes.DeleteJobs], s => s.DeleteJobs([names.Job]).AsTask()),
        ["DeleteJobs(GroupMatcher<JobKey>, CancellationToken)"] = new([SchedulerRoutes.DeleteJobsByGroup], s => s.DeleteJobs(GroupMatcher<JobKey>.GroupEquals("group")).AsTask()),
        ["TriggerJob(JobKey, JobDataMap, CancellationToken)"] = new([SchedulerRoutes.TriggerJob, SchedulerRoutes.TriggerJob], async s =>
        {
            await s.TriggerJob(names.Job);
            await s.TriggerJob(names.Job, new JobDataMap { ["reason"] = "rerun" });
        }),
        ["Interrupt(JobKey, CancellationToken)"] = new([SchedulerRoutes.InterruptJob], s => s.Interrupt(names.Job).AsTask()),
        ["InterruptFireInstance(String, CancellationToken)"] = new([SchedulerRoutes.InterruptJobInstance], s => s.InterruptFireInstance(names.FireInstanceId).AsTask()),

        ["PauseJob(JobKey, CancellationToken)"] = new([SchedulerRoutes.PauseJob], s => s.PauseJob(names.Job).AsTask()),
        ["PauseJobWith(JobKey, PauseDetails, CancellationToken)"] = new([SchedulerRoutes.PauseJob], s => s.PauseJobWith(names.Job, Why).AsTask()),
        ["PauseJobs(IReadOnlyCollection<JobKey>, CancellationToken)"] = new([SchedulerRoutes.PauseJobKeys], s => s.PauseJobs([names.Job]).AsTask()),
        ["PauseJobsWith(IReadOnlyCollection<JobKey>, PauseDetails, CancellationToken)"] = new([SchedulerRoutes.PauseJobKeys, SchedulerRoutes.PauseJobKeys], async s =>
        {
            await s.PauseJobsWith([names.Job], Why);
            await s.PauseJobsWith([names.Job], null);
        }),
        ["PauseJobGroups(GroupMatcher<JobKey>, CancellationToken)"] = new([SchedulerRoutes.PauseJobs], s => s.PauseJobGroups(GroupMatcher<JobKey>.AnyGroup()).AsTask()),
        ["PauseJobGroupsWith(GroupMatcher<JobKey>, PauseDetails, CancellationToken)"] = new([SchedulerRoutes.PauseJobs], s => s.PauseJobGroupsWith(GroupMatcher<JobKey>.GroupStartsWith("gr"), Why).AsTask()),
        ["ResumeJob(JobKey, CancellationToken)"] = new([SchedulerRoutes.ResumeJob], s => s.ResumeJob(names.Job).AsTask()),
        ["ResumeJobs(IReadOnlyCollection<JobKey>, CancellationToken)"] = new([SchedulerRoutes.ResumeJobKeys], s => s.ResumeJobs([names.Job]).AsTask()),
        ["ResumeJobGroups(GroupMatcher<JobKey>, CancellationToken)"] = new([SchedulerRoutes.ResumeJobs], s => s.ResumeJobGroups(GroupMatcher<JobKey>.GroupEndsWith("up")).AsTask()),
        ["PauseTrigger(TriggerKey, CancellationToken)"] = new([SchedulerRoutes.PauseTrigger], s => s.PauseTrigger(names.Trigger).AsTask()),
        ["PauseTriggerWith(TriggerKey, PauseDetails, CancellationToken)"] = new([SchedulerRoutes.PauseTrigger], s => s.PauseTriggerWith(names.Trigger, Why).AsTask()),
        ["PauseTriggers(IReadOnlyCollection<TriggerKey>, CancellationToken)"] = new([SchedulerRoutes.PauseTriggerKeys], s => s.PauseTriggers([names.Trigger]).AsTask()),
        ["PauseTriggersWith(IReadOnlyCollection<TriggerKey>, PauseDetails, CancellationToken)"] = new([SchedulerRoutes.PauseTriggerKeys, SchedulerRoutes.PauseTriggerKeys], async s =>
        {
            await s.PauseTriggersWith([names.Trigger], Why);
            await s.PauseTriggersWith([names.Trigger], null);
        }),
        ["PauseTriggerGroups(GroupMatcher<TriggerKey>, CancellationToken)"] = new([SchedulerRoutes.PauseTriggers], s => s.PauseTriggerGroups(GroupMatcher<TriggerKey>.GroupContains("ou")).AsTask()),
        ["PauseTriggerGroupsWith(GroupMatcher<TriggerKey>, PauseDetails, CancellationToken)"] = new([SchedulerRoutes.PauseTriggers], s => s.PauseTriggerGroupsWith(GroupMatcher<TriggerKey>.GroupEquals("group"), Why).AsTask()),
        ["ResumeTrigger(TriggerKey, CancellationToken)"] = new([SchedulerRoutes.ResumeTrigger], s => s.ResumeTrigger(names.Trigger).AsTask()),
        ["ResumeTriggers(IReadOnlyCollection<TriggerKey>, CancellationToken)"] = new([SchedulerRoutes.ResumeTriggerKeys], s => s.ResumeTriggers([names.Trigger]).AsTask()),
        ["ResumeTriggerGroups(GroupMatcher<TriggerKey>, CancellationToken)"] = new([SchedulerRoutes.ResumeTriggers], s => s.ResumeTriggerGroups(GroupMatcher<TriggerKey>.GroupEquals("group")).AsTask()),
        ["GetTriggerPause(TriggerKey, CancellationToken)"] = new([SchedulerRoutes.GetTriggerState], s => s.GetTriggerPause(names.Trigger).AsTask()),
        ["GetTriggerGroupPause(String, CancellationToken)"] = new([SchedulerRoutes.IsTriggerGroupPaused], s => s.GetTriggerGroupPause(names.Group).AsTask()),
        ["GetJobGroupPause(String, CancellationToken)"] = new([SchedulerRoutes.IsJobGroupPaused], s => s.GetJobGroupPause(names.Group).AsTask()),

        ["QueryJobs(JobQuery, CancellationToken)"] = new([SchedulerRoutes.QueryJobs], s => s.QueryJobs(new JobQuery { Group = GroupMatcher<JobKey>.GroupEquals("group"), Skip = 1, Take = 5, IncludeTotalCount = true }).AsTask()),
        ["QueryTriggers(TriggerQuery, CancellationToken)"] = new([SchedulerRoutes.QueryTriggers], s => s.QueryTriggers(new TriggerQuery { Job = names.Job, State = TriggerState.Paused }).AsTask()),
        ["QueryJobGroups(JobGroupQuery, CancellationToken)"] = new([SchedulerRoutes.QueryJobGroups], s => s.QueryJobGroups(new JobGroupQuery { Paused = true }).AsTask()),
        ["QueryTriggerGroups(TriggerGroupQuery, CancellationToken)"] = new([SchedulerRoutes.QueryTriggerGroups], s => s.QueryTriggerGroups(new TriggerGroupQuery { Name = NameMatcher.NameStartsWith("gr") }).AsTask()),
        ["QueryCalendarNames(CalendarQuery, CancellationToken)"] = new([SchedulerRoutes.QueryCalendarNames], s => s.QueryCalendarNames(new CalendarQuery { Take = PagedQuery.All }).AsTask()),
        ["GetJobDetails(IReadOnlyCollection<JobKey>, CancellationToken)"] = new([SchedulerRoutes.FetchJobs], s => s.GetJobDetails([names.Job]).AsTask()),
        ["GetTriggers(IReadOnlyCollection<TriggerKey>, CancellationToken)"] = new([SchedulerRoutes.FetchTriggers], s => s.GetTriggers([names.Trigger]).AsTask()),
        ["GetJobDetail(JobKey, CancellationToken)"] = new([SchedulerRoutes.GetJobDetails], s => s.GetJobDetail(names.Job).AsTask()),
        ["GetTrigger(TriggerKey, CancellationToken)"] = new([SchedulerRoutes.GetTrigger], s => s.GetTrigger(names.Trigger).AsTask()),
        ["GetTriggerState(TriggerKey, CancellationToken)"] = new([SchedulerRoutes.GetTriggerState], s => s.GetTriggerState(names.Trigger).AsTask()),
        ["GetUpcomingFireTimes(TriggerKey, Int32, CancellationToken)"] = new([SchedulerRoutes.GetTriggerFireTimes], s => ((IUpcomingFireTimesScheduler) s).GetUpcomingFireTimes(names.Trigger, 10).AsTask()),
        ["ReadFireInstanceLog(FireInstanceLogRequest, CancellationToken)"] = new([SchedulerRoutes.GetFireInstanceLog], s => ((IFireInstanceLogScheduler) s).ReadFireInstanceLog(
            new FireInstanceLogRequest(names.FireInstanceId, After: 2, Take: 10, SchedulerInstanceId: "node-b")).AsTask()),
        ["QueryUpcomingFires(UpcomingFiresQuery, CancellationToken)"] = new([SchedulerRoutes.QueryUpcomingFires], s => ((IUpcomingFiresScheduler) s).QueryUpcomingFires(
            new UpcomingFiresQuery(null, TimeProvider.System.GetUtcNow().AddHours(1), "group", 10)).AsTask()),
        ["QueryDescribedTriggers(TriggerQuery, CancellationToken)"] = new([SchedulerRoutes.QueryTriggers], s => ((IScheduleDescribingScheduler) s).QueryDescribedTriggers(new TriggerQuery { Job = names.Job }).AsTask()),
        ["GetJobHealth(JobHealthQuery, CancellationToken)"] = new([SchedulerRoutes.QueryJobHealth, SchedulerRoutes.FetchJobHealth], async s =>
        {
            IJobHealthScheduler health = (IJobHealthScheduler) s;
            await health.GetJobHealth(new JobHealthQuery());
            await health.GetJobHealth(new JobHealthQuery { Jobs = [names.Job] });
        }),
        ["ResetTriggerFromErrorState(TriggerKey, CancellationToken)"] = new([SchedulerRoutes.ResetTriggerFromErrorState], s => s.ResetTriggerFromErrorState(names.Trigger).AsTask()),
        ["ResetTriggersFromErrorState(IReadOnlyCollection<TriggerKey>, CancellationToken)"] = new([SchedulerRoutes.ResetTriggerKeysFromErrorState], s => s.ResetTriggersFromErrorState([names.Trigger]).AsTask()),
        ["Exists(JobKey, CancellationToken)"] = new([SchedulerRoutes.CheckJobExists], s => s.Exists(names.Job).AsTask()),
        ["Exists(TriggerKey, CancellationToken)"] = new([SchedulerRoutes.CheckTriggerExists], s => s.Exists(names.Trigger).AsTask()),

        ["AddCalendar(String, ICalendar, AddCalendarOptions, CancellationToken)"] = new([SchedulerRoutes.AddCalendar], s => s.AddCalendar(names.Calendar, TestData.Wire.HolidayCalendar).AsTask()),
        ["DeleteCalendar(String, CancellationToken)"] = new([SchedulerRoutes.DeleteCalendar], s => s.DeleteCalendar(names.Calendar).AsTask()),
        ["GetCalendar(String, CancellationToken)"] = new([SchedulerRoutes.GetCalendar], s => s.GetCalendar(names.Calendar).AsTask()),
        ["Exists(String, CancellationToken)"] = new([SchedulerRoutes.CheckCalendarExists], s => s.Exists(names.Calendar).AsTask()),
    };

    /// <summary>
    /// The members a gateway's own handler answers over other reads of the target than the route the client
    /// sent, with the routes it sends instead. The answer is the same: the handler is the one every carrier
    /// runs, over the <see cref="IScheduler" /> the gateway reaches the target with.
    /// </summary>
    private static readonly Dictionary<string, string[]> ReExpressedThroughAGateway = new(StringComparer.Ordinal)
    {
        // The backfill is planned where the endpoint runs: the gateway reads the trigger and its calendar from
        // the target, and schedules the slots there.
        ["Backfill(TriggerKey, DateTimeOffset, DateTimeOffset, BackfillOptions, CancellationToken)"] =
            [SchedulerRoutes.GetTrigger.Name, SchedulerRoutes.ScheduleJob.Name],
        ["GetTriggerGroupPause(String, CancellationToken)"] = [SchedulerRoutes.QueryTriggerGroups.Name],
        ["GetJobGroupPause(String, CancellationToken)"] = [SchedulerRoutes.QueryJobGroups.Name],
    };

    /// <summary>
    /// The members <see cref="HttpScheduler" /> implements without asking the target, and why.
    /// </summary>
    private static readonly Dictionary<string, string> NotOverTheWire = new(StringComparer.Ordinal)
    {
        ["get_SchedulerName()"] = "the name the client was constructed with, which every request is addressed to",
        ["get_TimeProvider()"] = "the system clock: a clock cannot be fetched over a wire",
        ["get_Context()"] = "not supported: the context is a live object in the scheduler's own process",
        ["get_ListenerManager()"] = "not supported: listeners run where the jobs run",
    };

    /// <summary>
    /// The routes <see cref="HttpScheduler" /> never sends, and who does.
    /// </summary>
    private static readonly Dictionary<string, string> ServedToOtherClients = new(StringComparer.Ordinal)
    {
        [SchedulerRoutes.GetAllSchedulers.Name] = "a listing of the target's schedulers, which no IScheduler member asks for",
        [SchedulerRoutes.GetSchedulerContext.Name] = "the context, which HttpScheduler refuses to pretend to hold",
        [SchedulerRoutes.GetJobTriggers.Name] = "GetTriggersOfJob is an extension over QueryTriggers and GetTriggers",
        [SchedulerRoutes.StreamEvents.Name] = "the event stream, read by HttpSchedulerEventReader",
        [SchedulerRoutes.QueryExecutionHistory.Name] = "history, read by HttpExecutionHistoryStore",
        [SchedulerRoutes.GetExecution.Name] = "history, read by HttpExecutionHistoryStore",
        [SchedulerRoutes.QueryMisfireHistory.Name] = "history, read by HttpExecutionHistoryStore",
        [SchedulerRoutes.CountMisfires.Name] = "history, read by HttpExecutionHistoryStore",
        [SchedulerRoutes.QueryJobRunStatuses.Name] = "per-job run statuses, read by HttpExecutionHistoryStore",
        [SchedulerRoutes.GetJobRunStatus.Name] = "per-job run statuses, read by HttpExecutionHistoryStore",
        [SchedulerRoutes.FetchJobRunStatuses.Name] = "per-job run statuses, read by HttpExecutionHistoryStore",
        [SchedulerRoutes.QueryTriggerRunStatuses.Name] = "per-trigger run statuses, read by HttpExecutionHistoryStore",
        [SchedulerRoutes.FetchTriggerRunStatuses.Name] = "per-trigger run statuses, read by HttpExecutionHistoryStore",
        [SchedulerRoutes.QueryExecutionStatistics.Name] = "run statistics, read by HttpExecutionHistoryStore",
        [SchedulerRoutes.QueryJobExecutionStatistics.Name] = "the ranking of jobs, read by HttpExecutionHistoryStore",
    };

    private static Task Read<T>(T value)
    {
        GC.KeepAlive(value);
        return Task.CompletedTask;
    }

    /// <summary>
    /// The members <see cref="HttpScheduler" /> implements itself, named as the contract declares them: every
    /// one of <see cref="IScheduler" />'s it does not leave to a default body, and
    /// <see cref="IBackfillingScheduler.Backfill" />, <see cref="IUpcomingFireTimesScheduler.GetUpcomingFireTimes" />,
    /// <see cref="IUpcomingFiresScheduler.QueryUpcomingFires" />, <see cref="IScheduleDescribingScheduler.QueryDescribedTriggers" /> and
    /// <see cref="IFireInstanceLogScheduler.ReadFireInstanceLog" /> and <see cref="IJobHealthScheduler.GetJobHealth" />, the
    /// internal contracts the backfill and fire-times extensions, the agenda, the described trigger listing, a running
    /// firing's log and the jobs needing attention send to it.
    /// </summary>
    private static IEnumerable<MethodInfo> ImplementedMembers()
    {
        foreach (Type contract in (Type[]) [typeof(IScheduler), typeof(IBackfillingScheduler), typeof(IUpcomingFireTimesScheduler), typeof(IUpcomingFiresScheduler), typeof(IScheduleDescribingScheduler), typeof(IFireInstanceLogScheduler), typeof(IJobHealthScheduler)])
        {
            InterfaceMapping map = typeof(HttpScheduler).GetInterfaceMap(contract);
            for (int i = 0; i < map.TargetMethods.Length; i++)
            {
                if (map.TargetMethods[i].DeclaringType == typeof(HttpScheduler))
                {
                    yield return map.InterfaceMethods[i];
                }
            }
        }
    }

    private static string Signature(MethodInfo method)
    {
        return $"{method.Name}({string.Join(", ", method.GetParameters().Select(parameter => TypeName(parameter.ParameterType)))})";
    }

    private static string TypeName(Type type)
    {
        if (!type.IsGenericType)
        {
            return type.Name;
        }

        string name = type.Name[..type.Name.IndexOf('`', StringComparison.Ordinal)];
        return $"{name}<{string.Join(", ", type.GetGenericArguments().Select(TypeName))}>";
    }

    /// <summary>
    /// A scheduler that answers every read <see cref="HttpScheduler" /> makes with something the endpoint
    /// can put on the wire, so each request is seen through to a success.
    /// </summary>
    private static IScheduler AnsweringScheduler()
    {
        IScheduler fake = A.Fake<IScheduler>();
        A.CallTo(() => fake.SchedulerName).Returns(TestData.SchedulerName);
        A.CallTo(() => fake.GetMetadata(A<CancellationToken>._)).Returns(TestData.Wire.Metadata);
        A.CallTo(() => fake.GetExecutionLimits(A<CancellationToken>._)).Returns((ExecutionLimits?) null);
        A.CallTo(() => fake.GetJobDetail(A<JobKey>._, A<CancellationToken>._)).Returns(TestData.JobDetail);
        A.CallTo(() => fake.GetTrigger(A<TriggerKey>._, A<CancellationToken>._)).Returns(TestData.Wire.SimpleTrigger);
        A.CallTo(() => fake.GetCalendar(A<string>._, A<CancellationToken>._)).Returns(TestData.Wire.HolidayCalendar);
        A.CallTo(() => fake.QueryJobs(A<JobQuery>._, A<CancellationToken>._)).Returns(new PagedResult<JobHeader>([], HasMore: false));
        A.CallTo(() => fake.QueryTriggers(A<TriggerQuery>._, A<CancellationToken>._)).Returns(new PagedResult<TriggerHeader>([], HasMore: false));
        A.CallTo(() => fake.QueryJobGroups(A<JobGroupQuery>._, A<CancellationToken>._)).Returns(new PagedResult<JobGroup>([], HasMore: false));
        A.CallTo(() => fake.QueryTriggerGroups(A<TriggerGroupQuery>._, A<CancellationToken>._)).Returns(new PagedResult<TriggerGroup>([], HasMore: false));
        A.CallTo(() => fake.QueryCalendarNames(A<CalendarQuery>._, A<CancellationToken>._)).Returns(new PagedResult<string>([], HasMore: false));
        A.CallTo(() => fake.QueryFireInstances(A<FireInstanceQuery>._, A<CancellationToken>._)).Returns(new PagedResult<FireInstance>([], HasMore: false));

        // The backfill the host runs reads its own clock, and finds none of the slots it schedules stored yet.
        A.CallTo(() => fake.TimeProvider).Returns(TimeProvider.System);
        A.CallTo(() => fake.GetTriggers(A<IReadOnlyCollection<TriggerKey>>._, A<CancellationToken>._)).Returns(new List<ITrigger>());
        return fake;
    }

    /// <summary>
    /// The answering scheduler, reading a running firing's log as the scheduler Quartz builds does, which a fake
    /// cannot: the capability is internal to a strong-named assembly the fakes' proxies cannot see into.
    /// </summary>
    /// <remarks>
    /// A decorator, so everything else is the fake's, as it was with the fake bound alone: the decorator's other
    /// capabilities end in the fake and compose over it.
    /// </remarks>
    private sealed class LogAnsweringScheduler(IScheduler inner) : DelegatingScheduler(inner), IFireInstanceLogScheduler, IJobHealthScheduler
    {
        ValueTask<List<JobHealth>> IJobHealthScheduler.GetJobHealth(JobHealthQuery query, CancellationToken cancellationToken)
        {
            return new ValueTask<List<JobHealth>>([]);
        }

        ValueTask<FireInstanceLog> IFireInstanceLogScheduler.ReadFireInstanceLog(FireInstanceLogRequest request, CancellationToken cancellationToken)
        {
            return new ValueTask<FireInstanceLog>(new FireInstanceLog(
                FireInstanceLogState.Running,
                request.SchedulerInstanceId ?? "node-a",
                ["2026-11-24T10:00:00.000Z info Job: one more line"],
                request.After + 1,
                Missed: 0,
                HasMore: false));
        }
    }

    /// <summary>
    /// A transport that is the agent carrier itself: the request goes in as the bytes the hub would have
    /// carried, and the answer comes back the same way, with the status and the problem detail noted.
    /// </summary>
    private sealed class CarrierTransport : IWireTransport
    {
        private readonly AgentCarrier carrier;

        public CarrierTransport(AgentCarrier carrier)
        {
            this.carrier = carrier;
        }

        public List<(WireRoute Route, int Status, string? Detail)> Answered { get; } = [];

        public async ValueTask<WireResponse> Send(WireRequest request, CancellationToken cancellationToken = default)
        {
            AgentRequest down = new()
            {
                Id = Guid.NewGuid().ToString("N"),
                Method = request.Route.Method,
                Path = request.Path,
                Body = request.Body,
            };

            AgentAnswer answer = await carrier.Handle(down, cancellationToken);

            string? detail = null;
            if (answer.Status is < 200 or > 299 && answer.Body.Length > 0)
            {
                detail = JsonSerializer.Deserialize(answer.Body, HttpApiJsonContext.Default.ProblemDetailsDto)?.Detail;
            }

            Answered.Add((request.Route, answer.Status, detail));
            return new WireResponse((HttpStatusCode) answer.Status, answer.Body);
        }
    }

    /// <summary>
    /// A transport that remembers every request it carries before handing it on.
    /// </summary>
    private sealed class RecordingTransport : IWireTransport
    {
        private readonly IWireTransport inner;

        public RecordingTransport(IWireTransport inner)
        {
            this.inner = inner;
        }

        public List<WireRequest> Sent { get; } = [];

        public ValueTask<WireResponse> Send(WireRequest request, CancellationToken cancellationToken = default)
        {
            Sent.Add(request);
            return inner.Send(request, cancellationToken);
        }
    }

    /// <summary>
    /// One request as the host served it: which endpoint ASP.NET Core routed it to, the values it read
    /// out of the path, and the status it answered with.
    /// </summary>
    private sealed record Served(string Method, string? EndpointName, Dictionary<string, string?> RouteValues, int Status);

    /// <summary>
    /// Wraps the host's whole pipeline, so that once a request has been answered the endpoint routing chose
    /// for it is still there to be read.
    /// </summary>
    private sealed class ServedRequests : IStartupFilter
    {
        private readonly Lock gate = new();
        private readonly List<Served> requests = [];

        public List<Served> Requests
        {
            get
            {
                lock (gate)
                {
                    return [.. requests];
                }
            }
        }

        public void Clear()
        {
            lock (gate)
            {
                requests.Clear();
            }
        }

        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
                await nextMiddleware(context);

                Served request = new(
                    context.Request.Method,
                    context.GetEndpoint()?.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName,
                    context.Request.RouteValues.ToDictionary(value => value.Key, value => value.Value?.ToString()),
                    context.Response.StatusCode);

                lock (gate)
                {
                    requests.Add(request);
                }
            });

            next(app);
        };
    }
}
