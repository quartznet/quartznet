using System.Net;
using System.Text;

namespace Quartz.Tests.Unit.HttpApi;

/// <summary>
/// <see cref="IScheduler.RescheduleJobWith" /> over HTTP (#4581): sent with the reschedule to a host that keeps
/// the pause in the replace, and kept in separate calls for one that would ignore it.
/// </summary>
public class HttpSchedulerReschedulePauseTest
{
    private const string DetailsPath = "/schedulers/Remote";
    private const string ReschedulePath = "/schedulers/Remote/triggers/reports/nightly/reschedule";
    private const string StatePath = "/schedulers/Remote/triggers/reports/nightly/state";
    private const string PausePath = "/schedulers/Remote/triggers/reports/nightly/pause";

    private static readonly TriggerKey triggerKey = new("nightly", "reports");

    private StubHandler handler;
    private HttpClient httpClient;

    [SetUp]
    public void SetUp()
    {
        handler = new StubHandler();
        handler.RespondTo(ReschedulePath, HttpStatusCode.OK, """{ "firstFireTimeUtc": "2031-06-18T02:30:00+00:00" }""");
        handler.RespondTo(StatePath, HttpStatusCode.OK,
            """{ "state": "Paused", "pause": { "reason": "quarter close", "requestedBy": "finance", "pausedAtUtc": "2031-03-31T18:00:00+00:00" } }""");
        handler.RespondTo(PausePath, HttpStatusCode.OK, """{ "applied": true }""");
        httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri("http://localhost:8080/")
        };
    }

    [TearDown]
    public void TearDown()
    {
        httpClient?.Dispose();
        handler?.Dispose();
        httpClient = null;
        handler = null;
    }

    [Test]
    public async Task AKeptPauseIsSentWithTheRescheduleToAHostThatKeepsIt()
    {
        handler.RespondTo(DetailsPath, HttpStatusCode.OK, SchedulerDetails("4.11.0.0"));
        HttpScheduler scheduler = Scheduler();

        (await scheduler.RescheduleJobWith(triggerKey, Trigger(), RescheduleJobOptions.KeepingPause)).Should().NotBeNull();
        await scheduler.RescheduleJobWith(triggerKey, Trigger(), new RescheduleJobOptions { PauseReason = "under review" });

        handler.Requests.Should().Equal(
        [
            "GET http://localhost:8080/schedulers/Remote",
            "POST http://localhost:8080/schedulers/Remote/triggers/reports/nightly/reschedule",
            "POST http://localhost:8080/schedulers/Remote/triggers/reports/nightly/reschedule"
        ], "the host's version is read once, and a 4.11 host decides the pause in the replace, so nothing else is asked");
        handler.Bodies[1].Should().Contain("\"keepPause\":true");
        handler.Bodies[2].Should().Contain("\"paused\":true").And.Contain("\"pauseReason\":\"under review\"");
    }

    [Test]
    public async Task AnOlderHostIsAskedForThePauseAndPausedAgainAfterTheReschedule()
    {
        handler.RespondTo(DetailsPath, HttpStatusCode.OK, SchedulerDetails("4.10.2.0"));
        HttpScheduler scheduler = Scheduler();

        (await scheduler.RescheduleJobWith(triggerKey, Trigger(), RescheduleJobOptions.KeepingPause)).Should().NotBeNull();

        handler.Requests.Should().Equal(
        [
            "GET http://localhost:8080/schedulers/Remote",
            "GET http://localhost:8080/schedulers/Remote/triggers/reports/nightly/state",
            "GET http://localhost:8080/schedulers/Remote/triggers/reports/nightly/state",
            "POST http://localhost:8080/schedulers/Remote/triggers/reports/nightly/reschedule",
            "POST http://localhost:8080/schedulers/Remote/triggers/reports/nightly/pause"
        ], "a 4.10 host would ignore the option and resume the trigger, so the pause is kept as the default member keeps it");
        handler.Bodies[3].Should().Contain("\"keepPause\":false", "the old host is sent the reschedule it understands");
        handler.Bodies[4].Should().Contain("\"reason\":\"quarter close\"").And.Contain("\"requestedBy\":\"finance\"");
    }

    [Test]
    public async Task ARescheduleThatAsksNothingAsksNothingFirst()
    {
        HttpScheduler scheduler = Scheduler();

        await scheduler.RescheduleJobWith(triggerKey, Trigger(), default);

        handler.Requests.Should().Equal(["POST http://localhost:8080/schedulers/Remote/triggers/reports/nightly/reschedule"],
            "default options are RescheduleJob, the request it always was");
    }

    private HttpScheduler Scheduler() => new("Remote", httpClient);

    private static ITrigger Trigger() => TriggerBuilder.Create()
        .WithIdentity(triggerKey)
        .ForJob("export", "reports")
        .WithCronSchedule("0 30 2 * * ?")
        .Build();

    private static string SchedulerDetails(string version) => $$"""
        {
          "schedulerInstanceId": "NON_CLUSTERED",
          "name": "Remote",
          "status": "Running",
          "threadPool": { "type": "Quartz.Impl.DefaultThreadPool", "size": 10 },
          "jobStore": { "type": "Quartz.Impl.RAMJobStore", "clustered": false, "persistent": false },
          "statistics": { "version": "{{version}}", "runningSince": null, "jobsExecuted": 0, "localExecutingJobs": 0 }
        }
        """;

    /// <summary>
    /// Answers a request by its path, recording every request it was sent and each body, empty for none.
    /// </summary>
    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, (HttpStatusCode Status, string Body)> byPath = new(StringComparer.Ordinal);

        public List<string> Bodies { get; } = [];

        public List<string> Requests { get; } = [];

        public void RespondTo(string path, HttpStatusCode status, string body)
        {
            byPath[path] = (status, body);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Bodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
            Requests.Add($"{request.Method} {request.RequestUri}");

            (HttpStatusCode status, string content) = byPath.TryGetValue(request.RequestUri!.AbsolutePath, out (HttpStatusCode Status, string Body) routed)
                ? routed
                : (HttpStatusCode.NotFound, "");

            return new HttpResponseMessage(status)
            {
                Content = new StringContent(content, Encoding.UTF8, "application/json")
            };
        }
    }
}
