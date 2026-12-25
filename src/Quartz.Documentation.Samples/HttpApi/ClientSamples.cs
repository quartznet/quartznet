using System.Net.Http;
using System.Net.Http.Headers;

using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

using Quartz.Extensibility;
using Quartz.Serialization.SystemTextJson;

namespace Quartz.Documentation.Samples.HttpApi;

/// <summary>
/// Samples for docs/_content/docs/4.x/http-api/client.md.
/// </summary>
public static class ClientSamples
{
    public static void Register(WebApplicationBuilder builder)
    {
        #region sample_http_api_client_register

        // Program.cs
        builder.Services.AddTransient<BearerTokenHandler>();

        builder.Services
            .AddHttpClient("reports", client =>
            {
                // the site plus the API path, with a slash at the end
                client.BaseAddress = new Uri("https://reports.example.com/quartz-api/");
                client.Timeout = TimeSpan.FromSeconds(10);
            })
            .AddHttpMessageHandler<BearerTokenHandler>();

        builder.Services.AddQuartzHttpClient(
            schedulerName: "Reports",
            httpClientName: "reports");

        #endregion
    }

    #region sample_http_api_client_use

    public sealed class ReportOperations(IScheduler scheduler)
    {
        public async ValueTask RunNow(CancellationToken cancellationToken)
        {
            await scheduler.TriggerJob(
                new JobKey("nightly-report", "reports"),
                cancellationToken: cancellationToken);
        }
    }

    #endregion

    #region sample_http_api_client_token

    public sealed class BearerTokenHandler(ITokenSource tokens) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string token = await tokens.GetToken(cancellationToken);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return await base.SendAsync(request, cancellationToken);
        }
    }

    #endregion

    public interface ITokenSource
    {
        ValueTask<string> GetToken(CancellationToken cancellationToken);
    }

    public static void BesideLocal(WebApplicationBuilder builder)
    {
        #region sample_http_api_client_beside_local

        builder.AddQuartz(q => q.AddDeclaredJobs());                // IScheduler
        builder.Services.AddQuartzHttpClient("Reports", "reports"); // by its key only

        #endregion
    }

    #region sample_http_api_client_keyed

    public sealed class ReportController(
        [FromKeyedServices("Reports")] IScheduler reports);

    #endregion

    public static async ValueTask WithoutContainer()
    {
        #region sample_http_api_client_without_container

        using HttpClient http = new()
        {
            BaseAddress = new Uri("https://reports.example.com/quartz-api/")
        };
        IScheduler scheduler = new HttpScheduler("Reports", http);

        await scheduler.TriggerJob(new JobKey("nightly-report", "reports"));

        #endregion
    }

    public static void Gateway(WebApplicationBuilder builder)
    {
        #region sample_http_api_client_gateway

        // The scheduler the dashboard host lists as w1/QuartzScheduler
        builder.Services.AddQuartzHttpClient(options =>
        {
            options.SchedulerName = "QuartzScheduler";
            options.GatewayTarget = "w1";
            options.HttpClientName = "quartz-host";
        });

        #endregion
    }

    public static async ValueTask Status(IScheduler scheduler, CancellationToken cancellationToken)
    {
        #region sample_http_api_client_status

        SchedulerStatus status = await scheduler.GetStatus(cancellationToken);
        string node = await scheduler.GetSchedulerInstanceId(cancellationToken);

        // both, and more, in one request
        SchedulerMetadata metadata = await scheduler.GetMetadata(cancellationToken);

        #endregion
    }

    public static async ValueTask Query(IScheduler scheduler, CancellationToken cancellationToken)
    {
        #region sample_http_api_client_query

        PagedResult<TriggerHeader> page = await scheduler.QueryTriggers(
            new TriggerQuery
            {
                Group = GroupMatcher<TriggerKey>.GroupStartsWith("reports-"),
                State = TriggerState.Error,
                Take = 100
            },
            cancellationToken);

        #endregion
    }

    public static async ValueTask History(IServiceProvider provider, CancellationToken cancellationToken)
    {
        #region sample_http_api_client_history

        IExecutionHistoryStore history =
            provider.GetRequiredKeyedService<IExecutionHistoryStore>("Reports");

        PagedResult<ExecutionHistoryEntry> failures = await history.QueryExecutions(
            new ExecutionHistoryQuery
            {
                SchedulerName = "Reports",
                Results = [JobRunResult.Failed]
            },
            cancellationToken);

        #endregion
    }

    public static void Serializers(WebApplicationBuilder builder)
    {
        #region sample_http_api_client_serializers

        builder.Services.AddSingleton(_ =>
        {
            SystemTextJsonSerializerRegistry registry = new();
            registry.AddTriggerSerializer<MyTrigger>(new MyTriggerSerializer());
            return registry;
        });

        #endregion
    }
}
