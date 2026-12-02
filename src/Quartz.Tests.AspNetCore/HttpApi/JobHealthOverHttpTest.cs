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
using System.Net.Http.Json;
using System.Text.Json;

using FakeItEasy;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

using Quartz.Extensibility;
using Quartz.HttpApiContract;
using Quartz.Impl;
using Quartz.Tests.AspNetCore.Support;

namespace Quartz.Tests.AspNetCore.HttpApi;

/// <summary>
/// Which jobs need attention, over HTTP (#4502): the <c>…/jobs/health</c> and <c>…/jobs/health/fetch</c> routes,
/// answered in the host's process, and <see cref="HttpScheduler" />'s read of them.
/// </summary>
[NonParallelizable]
public sealed class JobHealthOverHttpTest
{
    private static readonly JobKey Failing = new("failing", "health");
    private static readonly JobKey Late = new("late", "health");
    private static readonly JobKey Fine = new("fine", "health");

    private readonly List<WebApplicationFactory<Program>> factories = [];
    private readonly List<IScheduler> schedulers = [];

    [TearDown]
    public async Task TearDown()
    {
        foreach (IScheduler scheduler in schedulers)
        {
            await scheduler.Shutdown(waitForJobsToComplete: false);
        }

        schedulers.Clear();

        foreach (WebApplicationFactory<Program> factory in factories)
        {
            await factory.DisposeAsync();
        }

        factories.Clear();
    }

    [Test]
    public async Task TheListingAnswersTheJobsThatNeedAttentionInTheShapeItDocuments()
    {
        Api api = await StartApi();

        using HttpResponseMessage response = await api.Client.GetAsync($"schedulers/{api.SchedulerName}/jobs/health");
        string body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        using JsonDocument answer = JsonDocument.Parse(body);
        JsonElement[] jobs = [.. answer.RootElement.EnumerateArray()];
        jobs.Select(x => x.GetProperty("job").GetProperty("name").GetString()).Should().Equal(["late", "failing"],
            "gravest first: the unhealthy window before the degraded failure");

        JsonElement late = jobs[0];
        late.EnumerateObject().Select(x => x.Name).Should().Equal(["job", "status", "reasons", "requirement", "runStatus"]);
        late.GetProperty("status").GetString().Should().Be("Unhealthy", "a status travels as its name");
        late.GetProperty("requirement").GetProperty("within").GetString().Should().Be("01:00:00");
        late.GetProperty("requirement").GetProperty("status").GetString().Should().Be("Unhealthy");
        JsonElement reason = late.GetProperty("reasons").EnumerateArray().Should().ContainSingle().Subject;
        reason.GetProperty("kind").GetString().Should().Be("NoSuccessWithin");
        reason.GetProperty("succeededWithin").GetString().Should().Be("01:00:00");

        JsonElement failing = jobs[1].GetProperty("reasons").EnumerateArray().Should().ContainSingle().Subject;
        failing.GetProperty("kind").GetString().Should().Be("Failing");
        failing.GetProperty("status").GetString().Should().Be("Degraded");
        failing.GetProperty("consecutiveFailures").GetInt32().Should().Be(2);
        failing.GetProperty("lastFailureMessage").GetString().Should().Be("it broke");
    }

    /// <summary>
    /// The listing answers the jobs that need attention only, which is short by nature: an unpaged status of every job
    /// is not offered at View access. How a page of jobs is, the healthy included, is the fetch's.
    /// </summary>
    [Test]
    public async Task TheListingNeverAnswersTheHealthy()
    {
        Api api = await StartApi();

        JobHealthDto[] answer = (await api.Client.GetFromJsonAsync<JobHealthDto[]>(
            $"schedulers/{api.SchedulerName}/jobs/health?includeHealthy=true", api.Wire))!;

        answer.Select(x => x.Job.Name).Should().Equal(["late", "failing"], "the query string names nothing the route reads");
    }

    [Test]
    public async Task TheFetchAnswersForTheJobsItNames()
    {
        Api api = await StartApi();

        using HttpResponseMessage response = await api.Client.PostAsJsonAsync(
            $"schedulers/{api.SchedulerName}/jobs/health/fetch",
            new JobHealthFetchRequest([KeyDto.Create(Fine), KeyDto.Create(Failing)], IncludeHealthy: true),
            api.Wire);
        string body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        JobHealthDto[] answer = JsonSerializer.Deserialize<JobHealthDto[]>(body, api.Wire)!;
        answer.Select(x => x.Job.Name).Should().Equal(["failing", "fine"]);
    }

    [Test]
    public async Task HttpSchedulerReadsWhatTheHostAnswersInProcess()
    {
        Api api = await StartApi();
        await using HttpScheduler client = new(api.SchedulerName, api.Client);

        (await client.GetJobHealth()).Should().BeEquivalentTo(await api.Scheduler.GetJobHealth(), options => options.WithStrictOrdering());

        JobHealthQuery page = new() { Jobs = [Fine, Late], IncludeHealthy = true };
        (await client.GetJobHealth(page)).Should().BeEquivalentTo(await api.Scheduler.GetJobHealth(page), options => options.WithStrictOrdering());

        // Every job with the healthy: the job listing a page at a time, each page fetched, ordered as one answer is.
        JobHealthQuery every = new() { IncludeHealthy = true };
        (await client.GetJobHealth(every)).Should().BeEquivalentTo(await api.Scheduler.GetJobHealth(every), options => options.WithStrictOrdering());
        (await client.GetJobHealth(new JobHealthQuery { Jobs = [] })).Should().BeEmpty("nothing is asked for no jobs");
    }

    /// <summary>
    /// A host older than 4.10 has neither route: the listing is a bare <c>404</c>, and the fetch, whose path reads as a
    /// job's own route there, a <c>405</c>. Nothing else says which jobs need attention, so the client says so.
    /// </summary>
    [TestCase(HttpStatusCode.NotFound)]
    [TestCase(HttpStatusCode.MethodNotAllowed)]
    public async Task AHostOlderThan410CannotSay(HttpStatusCode answer)
    {
        Api api = await StartApi();
        WithoutTheHealthRoutes transport = new(new HttpWireTransport(api.Client), answer);
        await using HttpScheduler client = new(api.SchedulerName, transport, jsonSerializerOptions: null, serializerRegistry: null);

        Func<Task> listing = async () => await client.GetJobHealth();
        Func<Task> fetch = async () => await client.GetJobHealth(new JobHealthQuery { Jobs = [Fine] });

        await listing.Should().ThrowAsync<NotSupportedException>().WithMessage("*older than 4.10*");
        await fetch.Should().ThrowAsync<NotSupportedException>().WithMessage("*older than 4.10*");
    }

    [Test]
    public async Task ARealHostAnswersAPostToAJobsOwnPath405()
    {
        Api api = await StartApi();

        using HttpResponseMessage response = await api.Client.PostAsJsonAsync($"schedulers/{api.SchedulerName}/jobs/older/fetch", new { jobs = Array.Empty<object>() });

        response.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed,
            "which is what a host before 4.10 answers the fetch, so the client reads a 405 as a host that cannot say");
    }

    [Test]
    public async Task AJobAbsentFromTheHostIsNotFoundOnlyWhenTheSchedulerIs()
    {
        Api api = await StartApi();
        await using HttpScheduler client = new("no-such-scheduler", api.Client);

        Func<Task> read = async () => await client.GetJobHealth();

        await read.Should().ThrowAsync<SchedulerException>("a 404 with problem details names a scheduler the host does not have, not an old host");
    }

    [Test]
    public async Task AHandWrittenSchedulerOnTheHostIsNotServedAndTheClientSaysWhy()
    {
        TestContentRoot.Apply();
        WebApplicationFactory<Program> host = new();
        factories.Add(host);

        string schedulerName = $"hand-written-{Guid.NewGuid():N}";
        IScheduler handWritten = A.Fake<IScheduler>();
        A.CallTo(() => handWritten.SchedulerName).Returns(schedulerName);
        host.Services.GetRequiredService<ISchedulerRepository>().Bind(handWritten);
        using HttpClient http = host.CreateClient();

        using HttpResponseMessage response = await http.GetAsync($"schedulers/{schedulerName}/jobs/health");
        string body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.NotImplemented, body);
        using JsonDocument problem = JsonDocument.Parse(body);
        problem.RootElement.GetProperty(HttpApiConstants.ProblemDetailsExceptionType).GetString().Should().Be(nameof(NotSupportedException));

        await using HttpScheduler client = new(schedulerName, http);
        Func<Task> read = async () => await client.GetJobHealth();

        await read.Should().ThrowAsync<NotSupportedException>().WithMessage($"*'{schedulerName}'*cannot say which of its jobs need attention*",
            "the host's own words, not a fault to retry");
    }

    [Test]
    public async Task TheRoutesAreReadsAReadOnlyApiServes()
    {
        Api api = await StartApi(readOnly: true);

        using HttpResponseMessage listing = await api.Client.GetAsync($"schedulers/{api.SchedulerName}/jobs/health");
        using HttpResponseMessage fetch = await api.Client.PostAsJsonAsync(
            $"schedulers/{api.SchedulerName}/jobs/health/fetch",
            new JobHealthFetchRequest([KeyDto.Create(Fine)]),
            api.Wire);

        listing.StatusCode.Should().Be(HttpStatusCode.OK, await listing.Content.ReadAsStringAsync());
        fetch.StatusCode.Should().Be(HttpStatusCode.OK, await fetch.Content.ReadAsStringAsync());
    }

    private async Task<Api> StartApi(bool readOnly = false)
    {
        TestContentRoot.Apply();

        WebApplicationFactory<Program> root = new();
        factories.Add(root);

        string schedulerName = $"job-health-{Guid.NewGuid():N}";
        WebApplicationFactory<Program> application = root.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.AddQuartzHttpApi(options => options.ReadOnly = readOnly);
            services.AddQuartz(schedulerName, quartz => quartz.UseInMemoryStore());
        }));
        factories.Add(application);

        IScheduler scheduler = await application.Services.GetRequiredKeyedService<ISchedulerFactory>(schedulerName).GetScheduler();
        schedulers.Add(scheduler);

        await scheduler.AddJob(JobBuilder.Create<HealthJob>().WithIdentity(Failing).StoreDurably().Build());
        await scheduler.AddJob(JobBuilder.Create<HealthJob>().WithIdentity(Late).StoreDurably().RequireSuccessWithin(TimeSpan.FromHours(1), HealthStatus.Unhealthy).Build());
        await scheduler.AddJob(JobBuilder.Create<HealthJob>().WithIdentity(Fine).StoreDurably().Build());

        IExecutionHistoryStore history = application.Services.GetRequiredService<IExecutionHistoryStore>();
        DateTimeOffset now = scheduler.TimeProvider.GetUtcNow();
        await history.AddExecution(Run(schedulerName, Failing, JobRunResult.Failed, now.AddMinutes(-2)));
        await history.AddExecution(Run(schedulerName, Failing, JobRunResult.Failed, now.AddMinutes(-1)));
        await history.AddExecution(Run(schedulerName, Late, JobRunResult.Succeeded, now.AddHours(-2)));
        await history.AddExecution(Run(schedulerName, Fine, JobRunResult.Succeeded, now.AddMinutes(-1)));

        JsonSerializerOptions wire = new JsonSerializerOptions(JsonSerializerDefaults.Web)
            .ConfigureWireFormat(application.Services.GetRequiredService<Serialization.SystemTextJson.SystemTextJsonSerializerRegistry>());

        return new Api(schedulerName, application.CreateClient(), scheduler, wire);
    }

    private static ExecutionHistoryEntry Run(string schedulerName, JobKey job, JobRunResult result, DateTimeOffset firedAt) => new(
        SchedulerName: schedulerName,
        SchedulerInstanceId: "node-a",
        JobGroup: job.Group,
        JobName: job.Name,
        TriggerGroup: job.Group,
        TriggerName: job.Name,
        FiredAtUtc: firedAt,
        Duration: TimeSpan.FromSeconds(1),
        Succeeded: result is JobRunResult.Succeeded,
        ExceptionMessage: result == JobRunResult.Failed ? "it broke" : null)
    {
        Result = result
    };

    private sealed record Api(string SchedulerName, HttpClient Client, IScheduler Scheduler, JsonSerializerOptions Wire);

    /// <summary>
    /// A host as 4.9 is to a 4.10 client: every route but the two health routes, which answer as an older host does.
    /// </summary>
    private sealed class WithoutTheHealthRoutes(IWireTransport inner, HttpStatusCode answer) : IWireTransport
    {
        public ValueTask<WireResponse> Send(WireRequest request, CancellationToken cancellationToken = default)
        {
            if (request.Route == SchedulerRoutes.QueryJobHealth)
            {
                return ValueTask.FromResult(new WireResponse(HttpStatusCode.NotFound, []));
            }

            return request.Route == SchedulerRoutes.FetchJobHealth
                ? ValueTask.FromResult(new WireResponse(answer, []))
                : inner.Send(request, cancellationToken);
        }
    }

    public sealed class HealthJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default) => default;
    }
}
