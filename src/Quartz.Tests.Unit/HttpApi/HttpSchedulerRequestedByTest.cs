using System.Net;
using System.Text;

using Quartz.HttpApiContract;

namespace Quartz.Tests.Unit.HttpApi;

/// <summary>
/// Who asked for a run, over HTTP (#4504): <c>HttpScheduler</c> sends it as the body's <c>requestedBy</c>, never as job
/// data, so a run that names a requester and carries nothing else stays at the host's Operate role.
/// </summary>
public class HttpSchedulerRequestedByTest
{
    private const string TriggerPath = "/schedulers/Remote/jobs/reports/nightly/trigger";
    private const string BackfillPath = "/schedulers/Remote/triggers/reports/nightly/backfill";

    private StubHandler handler;
    private HttpClient httpClient;

    [SetUp]
    public void SetUp()
    {
        handler = new StubHandler();
        handler.RespondTo(TriggerPath, HttpStatusCode.OK, "");
        handler.RespondTo(BackfillPath, HttpStatusCode.OK, """{ "slotsFound": 0, "scheduled": 0, "alreadyScheduled": 0, "firstSlot": null, "lastSlot": null, "triggers": [] }""");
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
    public async Task ARequesterAloneIsSentInItsOwnFieldWithNoJobData()
    {
        HttpScheduler scheduler = new("Remote", httpClient);

        await scheduler.TriggerJob(new JobKey("nightly", "reports"), new TriggerJobOptions { RequestedBy = "alice" });

        handler.LastRequestBody.Should().Contain("\"requestedBy\":\"alice\"")
            .And.NotContain(SchedulerConstants.RequestedBy, "the requester is lifted out of the map, so the host sees no job data");
        handler.LastRequestBody.Should().NotContain("\"jobData\":{", "a map that held only the requester is sent as none");
    }

    [Test]
    public async Task ARequesterBesideJobDataIsLiftedAndTheCallersMapIsLeftAlone()
    {
        HttpScheduler scheduler = new("Remote", httpClient);
        JobDataMap data = new() { ["region"] = "eu-west", [SchedulerConstants.RequestedBy] = "bob" };

        await scheduler.TriggerJob(new JobKey("nightly", "reports"), data);

        handler.LastRequestBody.Should().Contain("\"requestedBy\":\"bob\"").And.Contain("\"region\"")
            .And.NotContain(SchedulerConstants.RequestedBy);
        data.ContainsKey(SchedulerConstants.RequestedBy).Should().BeTrue("the map the caller passed is not changed");
    }

    [Test]
    public async Task ARunWithNeitherDataNorRequesterSendsNoBody()
    {
        HttpScheduler scheduler = new("Remote", httpClient);

        await scheduler.TriggerJob(new JobKey("nightly", "reports"));

        handler.Requests.Should().Equal(["POST http://localhost:8080" + TriggerPath]);
        handler.LastRequestBody.Should().BeNullOrEmpty("the request a 4.9 client sent, unchanged");
    }

    [Test]
    public async Task ABackfillSendsItsRequester()
    {
        HttpScheduler scheduler = new("Remote", httpClient);
        DateTimeOffset until = DateTimeOffset.UtcNow.AddHours(-1);

        await scheduler.Backfill(new TriggerKey("nightly", "reports"), until.AddDays(-1), until, new BackfillOptions { RequestedBy = "ops" });

        handler.LastRequestBody.Should().Contain("\"requestedBy\":\"ops\"");
    }

    [Test]
    public void TheBodysRequesterWinsOverTheAuthenticatedUser()
    {
        TriggerJobRequest.RequesterOf(new TriggerJobRequest(null, "alice"), "service-account").Should().Be("alice");
        TriggerJobRequest.RequesterOf(new TriggerJobRequest(null, " "), "service-account").Should().Be("service-account");
        TriggerJobRequest.RequesterOf(null, "service-account").Should().Be("service-account");
        TriggerJobRequest.RequesterOf(null, null).Should().BeNull();

        new BackfillRequest(DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch) { RequestedBy = "ops" }.AsOptions("service-account").RequestedBy.Should().Be("ops");
        new BackfillRequest(DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch).AsOptions("service-account").RequestedBy.Should().Be("service-account");
        BackfillRequest.Create(DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, new BackfillOptions { RequestedBy = "ops" }).RequestedBy.Should().Be("ops");
    }

    /// <summary>
    /// Answers a request by its path, recording every request it was sent and the last body.
    /// </summary>
    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, (HttpStatusCode Status, string Body)> byPath = new(StringComparer.Ordinal);

        public string LastRequestBody { get; private set; }

        public List<string> Requests { get; } = [];

        public void RespondTo(string path, HttpStatusCode status, string body)
        {
            byPath[path] = (status, body);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequestBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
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
