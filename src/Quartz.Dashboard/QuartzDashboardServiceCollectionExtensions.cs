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

using Microsoft.AspNetCore.Components.Endpoints.Infrastructure;
using Microsoft.AspNetCore.Components.Server.ProtectedBrowserStorage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

using Quartz.Dashboard.Plugins;
using Quartz.Dashboard.Services;
using Quartz.Util;

namespace Quartz;

public static class QuartzDashboardServiceCollectionExtensions
{
    public static IServiceCollection AddQuartzDashboard(
        this IServiceCollection services,
        Action<QuartzDashboardOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        OptionsBuilder<QuartzDashboardOptions> optionsBuilder = services
            .AddOptions<QuartzDashboardOptions>()
            .Validate(
                options => !string.IsNullOrWhiteSpace(options.DashboardPath) && options.DashboardPath.StartsWith('/'),
                "DashboardPath must start with '/'")
            .Validate(
                options => IsRoutableDashboardPath(options.DashboardPath),
                "DashboardPath must be a simple URL path: it cannot contain '{', '}', '?', '#', '.' or '..' segments, or empty segments ('//')")
            .Validate(
                options => !string.IsNullOrWhiteSpace(options.ApiPath) && options.ApiPath.StartsWith('/'),
                "ApiPath must start with '/'");

        if (configure is not null)
        {
            optionsBuilder.Configure(configure);
        }

        AddBlazorServer(services);

        // AddSignalRCore, because the Blazor Server registration above, the application's or the dashboard's, has
        // registered SignalR whole: AddSignalR again would set WebSocketOptions.KeepAliveInterval to zero once more,
        // after a keep-alive the application configured for its own WebSockets since.
        services.AddSignalRCore();
        services.AddHttpContextAccessor();

        services.TryAddScoped<IQuartzApiClient, InProcessQuartzApiClient>();
        services.TryAddScoped<PageAuthorization>();
        services.TryAddScoped<SchedulerState>();
        services.TryAddScoped<ToastService>();
        services.TryAddScoped<DashboardScript>();
        services.TryAddSingleton<IDashboardHistoryStore, DashboardHistoryStore>();
        services.TryAddSingleton<DashboardActionLogService>();

        services.Configure<QuartzOptions>(options =>
        {
            options["quartz.plugin.quartzDashboardLiveEvents.type"] = typeof(DashboardLiveEventsPlugin).AssemblyQualifiedNameWithoutVersion();
            options["quartz.plugin.quartzDashboardHistory.type"] = typeof(DashboardHistoryPlugin).AssemblyQualifiedNameWithoutVersion();
        });

        return services;
    }

    /// <summary>
    /// Registers the Blazor Server the dashboard renders with, unless the application has registered Blazor Server
    /// itself, whose registration then stays as the application made it (#4521).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Blazor's <c>AddServerSideBlazor</c>, which <c>AddInteractiveServerComponents</c> runs, is not idempotent. Each
    /// call registers the circuit hub's options again, after anything the application configured: SignalR's global
    /// options copied onto the hub, then Blazor's protocol. A second call puts the hub's <c>ClientTimeoutInterval</c>
    /// and <c>MaximumReceiveMessageSize</c> back to SignalR's defaults. An application that registers Blazor after this
    /// call needs nothing: its configuration runs after the dashboard's.
    /// </para>
    /// <para>
    /// Blazor Server is recognised by <see cref="ProtectedLocalStorage" />: a public type that only
    /// <c>AddServerSideBlazor</c> registers, the same way on every ASP.NET Core the dashboard runs on, and that nothing
    /// outside Blazor Server can use.
    /// </para>
    /// <para>
    /// The dashboard then adds only what its endpoints need beyond it, which an application that called
    /// <c>AddServerSideBlazor</c> alone lacks: the Razor components' endpoint services and the provider that maps the
    /// server render mode's endpoints. Both are added idempotently, so a Blazor Web App gets nothing new. The provider's
    /// type is Blazor's own and internal, so it is taken from a registration made aside rather than named.
    /// </para>
    /// </remarks>
    private static void AddBlazorServer(IServiceCollection services)
    {
        if (!ApplicationRegisteredBlazorServer(services))
        {
            services.AddRazorComponents().AddInteractiveServerComponents();
            return;
        }

        services.AddRazorComponents();

        ServiceCollection aside = new();
        aside.AddRazorComponents().AddInteractiveServerComponents();
        foreach (ServiceDescriptor descriptor in aside)
        {
            if (descriptor.ServiceType == typeof(RenderModeEndpointProvider))
            {
                services.TryAddEnumerable(descriptor);
            }
        }
    }

    private static bool ApplicationRegisteredBlazorServer(IServiceCollection services)
    {
        foreach (ServiceDescriptor descriptor in services)
        {
            if (descriptor.ServiceType == typeof(ProtectedLocalStorage))
            {
                return true;
            }
        }

        return false;
    }

    private static readonly char[] InvalidDashboardPathChars = ['{', '}', '?', '#'];

    /// <summary>
    /// Validates that <see cref="QuartzDashboardOptions.DashboardPath"/> is a plain URL path: the
    /// value is concatenated into route templates (where <c>{</c>/<c>}</c> would be parsed as route
    /// parameters) and percent-encoded for client-side comparisons (where <c>?</c>/<c>#</c> and
    /// <c>.</c>/<c>..</c> segments would be truncated or collapsed, diverging from the server route).
    /// </summary>
    private static bool IsRoutableDashboardPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            // the empty/whitespace case is reported by the "must start with '/'" validation
            return true;
        }

        string trimmed = path.Trim().Trim('/');
        if (trimmed.Length == 0)
        {
            // normalizes to the default "/quartz"
            return true;
        }

        foreach (string segment in trimmed.Split('/'))
        {
            if (segment.Length == 0
                || segment == "."
                || segment == ".."
                || segment.IndexOfAny(InvalidDashboardPathChars) >= 0)
            {
                return false;
            }
        }

        return true;
    }
}
