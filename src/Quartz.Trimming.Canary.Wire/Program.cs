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

using System.Runtime.CompilerServices;
using System.Text.Json;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using Quartz.HttpApiContract;

namespace Quartz.Trimming.Canary.Wire;

/// <summary>
/// Every wire Quartz puts a scheduler on, out of a trimmed or natively compiled publish, in one process
/// over one Kestrel: <c>Quartz.AspNetCore</c> serving a scheduler over the HTTP API, <c>Quartz.HttpClient</c>
/// driving it over a loopback socket, and <c>Quartz.Dashboard.Agent</c> dialling a second scheduler out
/// to a hub speaking the dashboard's half of the agent protocol.
/// </summary>
/// <remarks>
/// <para>
/// The halves share the socket and nothing else. The host has a container with the served scheduler and
/// the hub in it; the client has one of its own, holding nothing but <c>AddQuartzHttpClient</c>; the agent
/// has a third, holding a scheduler and <c>UseDashboardAgent</c>. So every step in <see cref="WireCheck" />
/// goes through a request delegate the source generator wrote, through the wire contract's generated
/// metadata on both sides, and through HTTP; and every step in <see cref="AgentCheck" /> goes through the
/// SignalR client and server binding the protocol's records with reflection switched off. The one exception
/// is the newer-host step, whose answer is the canned one <see cref="NewerHost" /> serves, read by a second
/// client.
/// </para>
/// <para>
/// One line per step, and a non-zero exit code when anything failed.
/// </para>
/// </remarks>
internal static class Program
{
    /// <summary>
    /// The served scheduler's name. The client is registered under it too, because a request names the
    /// scheduler it is for.
    /// </summary>
    internal const string SchedulerName = "WireCanary";

    public static async Task<int> Main()
    {
        TrimWitness.Run();

        Console.WriteLine($"IsReflectionEnabledByDefault: {JsonSerializer.IsReflectionEnabledByDefault}");
        Console.WriteLine($"IsDynamicCodeSupported: {RuntimeFeature.IsDynamicCodeSupported}");

        if (JsonSerializer.IsReflectionEnabledByDefault)
        {
            Console.WriteLine("FAIL reflection-is-off: JsonSerializer.IsReflectionEnabledByDefault is true, so this run proves nothing. Publish with PublishTrimmed=true.");
            return 1;
        }

        // A bound on the whole run, so a step that hangs ends the canary rather than the CI job around it.
        using CancellationTokenSource deadline = new(TimeSpan.FromMinutes(5), TimeProvider.System);

        bool passed;
        try
        {
            passed = await Run(deadline.Token).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            Console.WriteLine($"FAIL host: {e.GetType().FullName}: {e.Message}{Environment.NewLine}{e}");
            passed = false;
        }

        Console.WriteLine(passed
            ? "Quartz.Trimming.Canary.Wire: a scheduler served by Quartz.AspNetCore under an operation policy is scheduled, read, paused, resumed, triggered, watched and asked for its history through Quartz.HttpClient, which also reads a newer host's names, and refuses a viewer a change, and describes every endpoint to an OpenAPI generator with a JSON schema for each type; Quartz.Mcp lists its tools, lists the jobs, pauses a trigger and reschedules it with a confirmation token over JSON-RPC; and a second scheduler dials out through Quartz.Dashboard.Agent, registers, heartbeats, is read, scheduled, triggered and watched down the tunnel, refuses what it was told to, and says goodbye."
            : "Quartz.Trimming.Canary.Wire: a step failed.");

        return passed ? 0 : 1;
    }

    private static async Task<bool> Run(CancellationToken cancellationToken)
    {
        WebApplication host = BuildHost();
        await using ConfiguredAsyncDisposable hostDisposal = host.ConfigureAwait(false);

        await host.StartAsync(cancellationToken).ConfigureAwait(false);

        Uri siteRoot = SiteRoot(host);
        Uri apiAddress = new(siteRoot, "quartz-api/");
        Console.WriteLine($"PASS host: Quartz.AspNetCore serves '{SchedulerName}' at {apiAddress}");

        using HttpClient httpClient = new() { BaseAddress = apiAddress };

        ServiceProvider client = BuildClient(httpClient);
        await using ConfiguredAsyncDisposable clientDisposal = client.ConfigureAwait(false);

        using HttpClient newerHostClient = new() { BaseAddress = new Uri(siteRoot, NewerHost.Path) };

        ServiceProvider newerHost = BuildClient(newerHostClient);
        await using ConfiguredAsyncDisposable newerHostDisposal = newerHost.ConfigureAwait(false);

        bool passed = await WireCheck.Run(client, newerHost, cancellationToken).ConfigureAwait(false);

        // Every request above passed the operation policy as an administrator; these ask as a viewer.
        passed &= await OperatorRoles.Check(apiAddress, cancellationToken).ConfigureAwait(false);

        // The same scheduler through Quartz.Mcp, by raw JSON-RPC.
        passed &= await McpCheck.Run(host.Services, siteRoot, cancellationToken).ConfigureAwait(false);

        // The API's endpoints as an OpenAPI generator reads them: the API explorer and JsonSchemaExporter.
        passed &= await OpenApiCheck.Run(host.Services).ConfigureAwait(false);

        // The agent half runs whether or not the HTTP half passed: its failure, if it has one, is a
        // different package's, and a run that stopped at the first would say nothing about the second.
        Uri hubUri = new(siteRoot, AgentCanaryHub.Path.TrimStart('/'));
        Console.WriteLine($"PASS hub: the agent hub listens at {hubUri}");

        passed &= await AgentCheck.Run(host.Services, hubUri, cancellationToken).ConfigureAwait(false);

        await host.StopAsync(cancellationToken).ConfigureAwait(false);
        return passed;
    }

    /// <summary>
    /// The server half: a minimal-API host with a scheduler over the in-memory store, the HTTP API mapped,
    /// and the agent hub mapped beside it.
    /// </summary>
    private static WebApplication BuildHost()
    {
        // Rooted beside the executable rather than wherever it was started from, so the host watches no
        // directory it has no business in. CI starts it from the repository root.
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            ContentRootPath = AppContext.BaseDirectory,
        });

        // A port the operating system picks, on loopback. The only caller is this process.
        builder.WebHost.UseUrls("http://127.0.0.1:0");

        // Nothing on the console but the steps. A failure still says why: the problem details below carry
        // the server's stack trace, and the client's exception carries the problem details.
        builder.Logging.ClearProviders();

        builder.Services.AddQuartz(quartz =>
        {
            quartz.ConfigureScheduler(options => options.InstanceName = SchedulerName);

            // What the trimming how-to tells a host to do for a job type a caller may name: register it.
            // The request carries the type as a string, and this is what keeps the type for it to resolve to.
            quartz.AddJobType<WireCanaryJob>();

            // So the history route that reads one execution has a captured log to carry back.
            quartz.UseExecutionLogCapture();
        });

        // Started inside StartAsync rather than once the application has started. The client's first
        // request follows StartAsync at once, and would otherwise race the scheduler it asks about.
        builder.Services.AddQuartzHostedService(options => options.AwaitApplicationStarted = false);

        // Every route held to the operator roles, so the policy, its requirement and the route filter that
        // asks it run in the trimmed and native publish: the client's requests are an administrator's.
        OperatorRoles.Add(builder.Services);
        builder.Services.AddQuartzHttpApi(options =>
        {
            options.IncludeStackTraceInProblemDetails = true;
            options.OperationAuthorizationPolicy = OperatorRoles.Policy;
        });

        // What an OpenAPI generator reads the endpoints through (#4528): AddOpenApi() registers the same.
        builder.Services.AddEndpointsApiExplorer();

        // The MCP endpoint over the same scheduler, writable and held to the same operation policy (#4245).
        builder.Services.AddQuartzMcp(options =>
        {
            options.ReadOnly = false;
            options.OperationAuthorizationPolicy = OperatorRoles.Policy;
        });

        // The dashboard's half of the agent protocol, as far as the canary speaks it. The hub's payloads are
        // the contract's records, written and read through its generated metadata, which is the one way a
        // SignalR server serializes anything with reflection off - and the same call the dashboard makes.
        builder.Services.AddSingleton<AgentCanaryHubState>();
        builder.Services.AddSignalR()
            .AddJsonProtocol(json => AgentProtocol.ConfigureHubPayloads(json.PayloadSerializerOptions));

        WebApplication app = builder.Build();

        // Who the caller is, for the operation policy: the role the request names, or an administrator.
        app.UseAuthentication();

        // The API refuses to start without an authorization decision, and this is one: the only caller is
        // this process, over loopback, and the operation policy holds each route to its role.
        app.MapQuartzHttpApi().AllowAnonymous();

        // The canary's caller is this process, as for the API, and every tool is held to the operation policy.
        app.MapQuartzMcp(McpCheck.Path).AllowAnonymous();

        NewerHost.Map(app);

        // Where the agent dials in. The hub authorizes its own callers, by bearer token, as the dashboard's does.
        app.MapHub<AgentCanaryHub>(AgentCanaryHub.Path);

        return app;
    }

    /// <summary>
    /// Where Kestrel is serving, read back once it has bound its port, ending in <c>/</c> so that the
    /// paths under it resolve against it.
    /// </summary>
    private static Uri SiteRoot(WebApplication host)
    {
        IServerAddressesFeature addresses = host.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()
            ?? throw new InvalidOperationException("Kestrel reported no addresses.");

        return new Uri(addresses.Addresses.Single() + "/");
    }

    /// <summary>
    /// The client half: a container of its own, as a remote caller's would be.
    /// </summary>
    private static ServiceProvider BuildClient(HttpClient httpClient)
    {
        ServiceCollection services = new();

        // Handed over rather than built by IHttpClientFactory, because the address is only known once
        // Kestrel has bound its port.
        services.AddQuartzHttpClient(SchedulerName, _ => httpClient);

        return services.BuildServiceProvider();
    }
}
