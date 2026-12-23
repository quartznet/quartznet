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

using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Security.Cryptography;

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components.Endpoints;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Constraints;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

using Quartz.AspNetCore;
using Quartz.Dashboard;
using Quartz.Dashboard.Components;
using Quartz.Dashboard.Hubs;
using Quartz.HttpApiContract;

namespace Quartz;

/// <summary>
/// Maps the Quartz.NET Dashboard's pages, hub and assets into an application's routes.
/// </summary>
public static class QuartzDashboardEndpointRouteBuilderExtensions
{
    /// <summary>
    /// Maps the Quartz.NET Dashboard endpoints with its own Blazor component root, under the path
    /// <see cref="QuartzDashboardOptions.DashboardPath"/> configured — which defaults to <c>/quartz</c>.
    /// Use this overload when the host application does not have its own Blazor Server setup.
    /// </summary>
    /// <remarks>
    /// What comes back covers the dashboard's pages and its live-events hub together, so
    /// <c>RequireAuthorization()</c> or <c>AllowAnonymous()</c> on it is a statement about the dashboard
    /// rather than about half of it. Saying neither, and configuring neither
    /// <see cref="QuartzDashboardOptions.AuthorizationPolicy" /> nor a fallback policy, fails startup.
    /// </remarks>
    public static IEndpointConventionBuilder MapQuartzDashboard(this IEndpointRouteBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        return MapStandaloneDashboard(builder);
    }

    /// <summary>
    /// Maps the Quartz.NET Dashboard endpoints with its own Blazor component root, under the given route
    /// pattern.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Naming the path where the endpoints are mapped is how the rest of ASP.NET Core reads —
    /// <c>MapHealthChecks("/health")</c> — and it puts the route beside an application's other routes
    /// rather than in a registration callback somewhere else.
    /// </para>
    /// <para>
    /// The pattern given here wins over <see cref="QuartzDashboardOptions.DashboardPath"/>, whichever way
    /// that was set, and is held to the same rule: a plain URL path starting with <c>/</c>, with no
    /// <c>{</c>, <c>}</c>, <c>?</c>, <c>#</c>, <c>.</c> or <c>..</c> segments and no empty ones.
    /// </para>
    /// <para>
    /// There is no counterpart on the overload that takes an existing components builder, because the
    /// dashboard page routes are fixed at <c>/quartz</c> when integrating with an application's own
    /// Blazor root — the same reason a custom <see cref="QuartzDashboardOptions.DashboardPath"/> is
    /// rejected there.
    /// </para>
    /// </remarks>
    /// <param name="builder">The endpoint route builder.</param>
    /// <param name="pattern">The path the dashboard is served under, for example <c>/admin/quartz</c>.</param>
    public static IEndpointConventionBuilder MapQuartzDashboard(this IEndpointRouteBuilder builder, string pattern)
    {
        ArgumentNullException.ThrowIfNull(builder);

        if (string.IsNullOrWhiteSpace(pattern) || !pattern.StartsWith('/'))
        {
            throw new ArgumentException($"The route pattern is required and must start with '/', was '{pattern}'.", nameof(pattern));
        }

        if (!QuartzDashboardServiceCollectionExtensions.IsRoutableDashboardPath(pattern))
        {
            throw new ArgumentException(
                "The route pattern must be a simple URL path: it cannot contain '{', '}', '?', '#', '.' or '..' segments, or empty segments ('//').",
                nameof(pattern));
        }

        // Written onto the resolved options rather than kept locally: the dashboard's own components read
        // the same instance to build their links, their <base href> and their client-side route matching,
        // so a path that only the endpoints knew about would serve pages that navigate somewhere else.
        QuartzDashboardOptions options = builder.ServiceProvider.GetRequiredService<IOptions<QuartzDashboardOptions>>().Value;
        options.DashboardPath = pattern;

        return MapStandaloneDashboard(builder);
    }

    private static QuartzDashboardConventionBuilder MapStandaloneDashboard(IEndpointRouteBuilder builder)
    {
        // Map Blazor components at root level — pages already have /quartz prefix in @page directives
        RazorComponentsEndpointConventionBuilder components = builder
            .MapRazorComponents<QuartzDashboardApp>()
            .AddInteractiveServerRenderMode();
        components.Add(YieldToTheHostsFrameworkEndpoint);

        return MapQuartzDashboardCore(builder, components, dashboardOwnsComponents: true);
    }

    /// <summary>
    /// Ranks the dashboard's copy of an endpoint the framework maps for every <c>MapRazorComponents</c> root, such as
    /// <c>/_framework/opaque-redirect</c>, after the copy an application with a Blazor app of its own has at the same
    /// address. Two equal copies are an <c>AmbiguousMatchException</c> (#4645, dotnet/aspnetcore#70461).
    /// </summary>
    /// <remarks>
    /// <para>
    /// The application's copy is the one to answer, because the dashboard's carries the dashboard's authorization. The
    /// dashboard's still answers where it is the only one.
    /// </para>
    /// <para>
    /// The last segment becomes a parameter that takes only the same text, which routing ranks after the literal. A later
    /// <see cref="RouteEndpointBuilder.Order" /> would rank it after every other route of the application too, a
    /// catch-all included, and the Hot Reload settings are at the last order already. The raw text stays the address, which
    /// is what <see cref="TryForwardToRootEndpointAsync" /> finds the endpoint by.
    /// </para>
    /// </remarks>
    private static void YieldToTheHostsFrameworkEndpoint(EndpointBuilder endpointBuilder)
    {
        if (endpointBuilder is not RouteEndpointBuilder routeEndpointBuilder)
        {
            return;
        }

        RoutePattern address = routeEndpointBuilder.RoutePattern;
        if (address.RawText?.StartsWith("/_framework/", StringComparison.Ordinal) != true || address.Parameters.Count > 0)
        {
            return;
        }

        // Without a parameter in the route, every segment is one literal.
        RoutePatternLiteralPart file = (RoutePatternLiteralPart) address.PathSegments[^1].Parts[0];
        RoutePatternParameterPart sameFile = RoutePatternFactory.ParameterPart(
            "file",
            @default: null,
            RoutePatternParameterKind.Standard,
            RoutePatternFactory.Constraint(new StringRouteConstraint(file.Content)));
        routeEndpointBuilder.RoutePattern = RoutePatternFactory.Pattern(
            address.RawText,
            [.. address.PathSegments.SkipLast(1), RoutePatternFactory.Segment(sameFile)]);
    }

    /// <summary>
    /// Maps the Quartz.NET Dashboard endpoints into an existing Blazor Server application.
    /// Use this overload when the host application already calls
    /// <c>MapRazorComponents&lt;App&gt;().AddInteractiveServerRenderMode()</c>
    /// to avoid registering a second <c>/_blazor</c> SignalR endpoint.
    /// </summary>
    /// <remarks>
    /// The host application's interactive router must also be able to resolve the dashboard pages:
    /// add <c>typeof(QuartzDashboardApp).Assembly</c> to the <c>AdditionalAssemblies</c> of the
    /// <c>&lt;Router&gt;</c> in the host's <c>Routes.razor</c>. Otherwise the dashboard renders on the
    /// initial request but the interactive router replaces it with the application's not-found page
    /// once the circuit starts.
    /// </remarks>
    /// <example>
    /// <code>
    /// var blazor = endpoints.MapRazorComponents&lt;App&gt;()
    ///     .AddInteractiveServerRenderMode();
    ///
    /// endpoints.MapQuartzDashboard(blazor);
    /// </code>
    /// And in the host's <c>Routes.razor</c>:
    /// <code>
    /// &lt;Router AppAssembly="typeof(App).Assembly"
    ///         AdditionalAssemblies="new[] { typeof(Quartz.Dashboard.Components.QuartzDashboardApp).Assembly }"&gt;
    /// </code>
    /// </example>
    public static IEndpointConventionBuilder MapQuartzDashboard(
        this IEndpointRouteBuilder builder,
        RazorComponentsEndpointConventionBuilder existingComponents)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(existingComponents);

        // Register dashboard page components with the host's existing Blazor router
        existingComponents.AddAdditionalAssemblies(typeof(QuartzDashboardApp).Assembly);

        // Not existingComponents: that is the host's builder, and a convention put on it would reach the
        // host's own pages (#3066). What comes back reaches this assembly's pages and the hub, which is
        // what the caller meant by naming the dashboard.
        return MapQuartzDashboardCore(builder, existingComponents, dashboardOwnsComponents: false);
    }

    private static QuartzDashboardConventionBuilder MapQuartzDashboardCore(
        IEndpointRouteBuilder builder,
        RazorComponentsEndpointConventionBuilder components,
        bool dashboardOwnsComponents)
    {
        builder.ServiceProvider.GetRequiredService<QuartzMappedEndpoints>().Track(builder);

        QuartzDashboardOptions options = builder.ServiceProvider.GetRequiredService<IOptions<QuartzDashboardOptions>>().Value;
        string dashboardPath = options.TrimmedDashboardPath;

        bool hasCustomPath = options.HasCustomDashboardPath;
        if (hasCustomPath && !dashboardOwnsComponents)
        {
            throw new InvalidOperationException(
                $"A custom QuartzDashboardOptions.DashboardPath ('{options.DashboardPath}') is not supported when integrating with an existing Blazor application " +
                $"because the dashboard page routes are fixed at '{QuartzDashboardOptions.DefaultDashboardPath}'. " +
                "Use the MapQuartzDashboard() overload without an existing components builder to serve the dashboard under a custom path.");
        }

        if (hasCustomPath)
        {
            // Re-root the dashboard page endpoints from the compile-time /quartz prefix to the
            // configured path so the initial page load and enhanced navigations resolve (#3093).
            // Interactive navigation is handled by the dashboard's own route matching in Routes.razor.
            components.Add(endpointBuilder =>
            {
                if (endpointBuilder is not RouteEndpointBuilder routeEndpointBuilder)
                {
                    return;
                }

                string? rawText = routeEndpointBuilder.RoutePattern.RawText;
                if (string.IsNullOrEmpty(rawText) || rawText[0] != '/')
                {
                    return;
                }

                Type? componentType = GetComponentType(endpointBuilder);
                if (componentType is null)
                {
                    // The /_blazor circuit endpoints move under the dashboard path so a reverse proxy
                    // that forwards only the dashboard prefix can reach them (#3134); SignalR dispatch
                    // does not depend on the route pattern. Other framework-owned endpoints stay put:
                    // newer runtimes register the blazor.web.js script endpoint through this data
                    // source and it serves content keyed by its original path, so re-rooting it breaks
                    // it — the dashboard maps its own copy under the dashboard path instead.
                    // Standalone mode only: a custom path is rejected in integrated mode, so the
                    // builder never contains host application endpoints here.
                    if (rawText == "/_blazor" || rawText.StartsWith("/_blazor/", StringComparison.Ordinal))
                    {
                        routeEndpointBuilder.RoutePattern = RoutePatternFactory.Parse(dashboardPath + rawText);
                    }

                    return;
                }

                if (componentType.Assembly != typeof(QuartzDashboardApp).Assembly
                    || !rawText.StartsWith(QuartzDashboardOptions.DefaultDashboardPath, StringComparison.OrdinalIgnoreCase)
                    || (rawText.Length > QuartzDashboardOptions.DefaultDashboardPath.Length && rawText[QuartzDashboardOptions.DefaultDashboardPath.Length] != '/'))
                {
                    return;
                }

                routeEndpointBuilder.RoutePattern = RoutePatternFactory.Parse(string.Concat(dashboardPath, rawText.AsSpan(QuartzDashboardOptions.DefaultDashboardPath.Length)));
            });
        }

        // Map SignalR hub under the dashboard path
        HubEndpointConventionBuilder hub = builder.MapHub<QuartzDashboardHub>(dashboardPath + "/hub")
            .DisableAntiforgery();

        MapAgentHub(builder, options, dashboardPath);

        // An address under the dashboard that names no page: without an endpoint for it the host answered an empty
        // 404, and the dashboard's router, which draws "Page not found" in the layout, never ran. Standalone only: in
        // integrated hosting the application's router and pipeline own what an unknown address shows.
        RouteHandlerBuilder? notFound = dashboardOwnsComponents ? MapDashboardNotFound(builder, dashboardPath) : null;

        // Serve dashboard static web assets via endpoint routing as a fallback
        // for hosts that don't configure UseStaticFiles() (e.g., API-only projects)
        List<IEndpointConventionBuilder> assetEndpoints =
        [
            MapDashboardStaticAssets(builder, pathPrefix: string.Empty)
        ];

        if (hasCustomPath)
        {
            // With a custom path the shell renders a dashboard-rooted <base href>, so the browser
            // requests the static assets and the Blazor framework plumbing under the dashboard path.
            // Mirror them there so a reverse proxy that forwards only the dashboard prefix can reach
            // them (#3134); the root asset endpoint stays for backwards compatibility. The host's own
            // framework files and other libraries' static web assets are mirrored too, because the page
            // imports their JS initializers relative to the same base (#4224, #4553).
            assetEndpoints.Add(MapDashboardStaticAssets(builder, pathPrefix: dashboardPath));
            assetEndpoints.Add(MapDashboardFrameworkScript(builder, dashboardPath));
            assetEndpoints.Add(MapDashboardOpaqueRedirect(builder, dashboardPath));
            assetEndpoints.Add(MapDashboardHostFiles(builder, dashboardPath, "_framework"));
            assetEndpoints.Add(MapDashboardHostFiles(builder, dashboardPath, "_content"));
        }

        if (!string.IsNullOrWhiteSpace(options.AuthorizationPolicy))
        {
            string policyName = options.AuthorizationPolicy;
            hub.RequireAuthorization(policyName);
            notFound?.RequireAuthorization(policyName);

            // Gate static assets with the same policy as the rest of the dashboard so the endpoints
            // carry explicit authorization metadata and keep working in applications that use a
            // fail-closed FallbackPolicy (#3097).
            foreach (IEndpointConventionBuilder assetEndpoint in assetEndpoints)
            {
                assetEndpoint.RequireAuthorization(policyName);
            }

            if (dashboardOwnsComponents)
            {
                // Standalone mode: the components builder contains only dashboard endpoints (pages,
                // framework script and circuit endpoints), so the policy can safely cover them all.
                // This also keeps /_framework and /_blazor reachable in applications using a
                // fail-closed FallbackPolicy (#3097).
                components.RequireAuthorization(policyName);
            }
            else
            {
                // Integrated mode: apply the policy ONLY to dashboard page endpoints. Calling
                // RequireAuthorization on 'components' would otherwise apply to every endpoint owned
                // by the builder, including the host app's own pages (#3066).
                Assembly dashboardAssembly = typeof(QuartzDashboardApp).Assembly;
                components.Add(endpointBuilder =>
                {
                    if (GetComponentType(endpointBuilder)?.Assembly == dashboardAssembly)
                    {
                        endpointBuilder.Metadata.Add(new AuthorizeAttribute(policyName));
                    }
                });
            }
        }
        else
        {
            // Without a dashboard policy the dashboard adds no authorization of its own. The static
            // asset endpoints opt out of authorization so applications enforcing a fail-closed
            // FallbackPolicy can still load dashboard CSS/JS; the files are public package content (#3097).
            // The mirrors of the host's own files still hold each request to what the host says about
            // the file itself (MapDashboardHostFiles).
            foreach (IEndpointConventionBuilder assetEndpoint in assetEndpoints)
            {
                assetEndpoint.AllowAnonymous();
            }

            if (dashboardOwnsComponents)
            {
                // Standalone mode: the components builder contains only dashboard pages plus the
                // Blazor framework/circuit endpoints (e.g. /_blazor). Mark the non-page endpoints
                // AllowAnonymous so the circuit stays reachable under a fail-closed FallbackPolicy;
                // the dashboard pages and the live-events hub are intentionally left without
                // metadata so they remain governed by the host's policies and scheduler data is
                // never silently exposed to anonymous users (#3117).
                components.Add(endpointBuilder =>
                {
                    if (GetComponentType(endpointBuilder) is null)
                    {
                        endpointBuilder.Metadata.Add(new AllowAnonymousAttribute());
                    }
                });
            }

            // Integrated mode: the host owns its pages and Blazor plumbing, so the dashboard does
            // not touch the shared components builder here (#3066). Set
            // QuartzDashboardOptions.AuthorizationPolicy to make the dashboard reachable under a
            // fail-closed FallbackPolicy in that case.
        }

        // Says "Quartz mapped this" on the endpoint kinds that answer with scheduler data — the pages, the
        // "Page not found", whose layout names the schedulers, and the live-events hub. The static assets
        // have already decided for themselves above, and the Blazor circuit is plumbing that carries
        // nothing on its own, so neither is the guard's business.
        QuartzEndpointMarker marker = new(DashboardSurface, DashboardRemedies);
        hub.Add(endpointBuilder => endpointBuilder.Metadata.Add(marker));
        notFound?.Add(endpointBuilder => endpointBuilder.Metadata.Add(marker));
        components.Add(endpointBuilder =>
        {
            if (IsDashboardPage(endpointBuilder))
            {
                endpointBuilder.Metadata.Add(marker);
            }
        });

        return new QuartzDashboardConventionBuilder(
            components,
            dashboardOwnsComponents ? null : IsDashboardPage,
            notFound is null ? [hub] : [hub, notFound]);
    }

    /// <summary>
    /// Maps the answer to an address under the dashboard that names no page: the dashboard's own document, whose
    /// router finds no page for the address and draws "Page not found" in the layout, with status 404.
    /// </summary>
    /// <remarks>
    /// A fallback is tried only when no other endpoint matches, a page or the host's own. It leaves a path with a
    /// file extension alone, so a missing script or stylesheet stays a plain 404 rather than a page of HTML read as
    /// the file, and a file the host serves under the dashboard's path stays the host's. A request that is not a
    /// GET or a HEAD gets a plain 404 too: there is no page to post to.
    /// </remarks>
    private static RouteHandlerBuilder MapDashboardNotFound(IEndpointRouteBuilder builder, string dashboardPath)
    {
        return builder.MapFallback(dashboardPath + "/{**path:nonfile}", static (HttpContext context) =>
            HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method)
                ? (IResult) new RazorComponentResult<QuartzDashboardApp> { StatusCode = StatusCodes.Status404NotFound }
                : Results.NotFound())
            .ExcludeFromDescription();
    }

    private const string DashboardSurface = "The Quartz dashboard";

    private const string DashboardRemedies = """
          - app.MapQuartzDashboard().RequireAuthorization() authorizes its pages and its live-events hub;
          - services.AddQuartzDashboard(options => options.AuthorizationPolicy = "...") authorizes those and the static assets and the Blazor circuit with them;
          - app.MapQuartzDashboard().AllowAnonymous() serves it to anyone, deliberately.
        """;

    private const string AgentHubSurface = "The Quartz dashboard's agent hub";

    private const string AgentHubRemedies = """
          - services.AddQuartzDashboard(options => options.AcceptAgents(agents => agents.Tokens.Primary = "...")) authenticates agents with a bearer token Quartz checks itself;
          - services.AddQuartzDashboard(options => options.AcceptAgents(agents => agents.AuthorizationPolicy = "...")) holds the hub to the host's own authentication;
          - both at once apply both. The RequireAuthorization() on what MapQuartzDashboard returns does not reach the agent hub: humans and machines authenticate differently.
        """;

    /// <summary>
    /// Maps the agent hub when the dashboard accepts agents, outside what <c>MapQuartzDashboard</c>
    /// returns: the authorization an application puts on the dashboard is for its visitors, and the
    /// hub's is stated in <see cref="QuartzDashboardOptions.AcceptAgents" /> and nowhere else.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The guard reads the marker: a token says the hub authenticates by options, a policy puts
    /// <c>IAuthorizeData</c> on the endpoint, and a hub with neither fails startup naming both remedies.
    /// </para>
    /// <para>
    /// A hub authenticated by token alone says <c>AllowAnonymous</c> to the host: the hardening this
    /// package recommends is a fail-closed <c>FallbackPolicy</c>, under which an endpoint that states
    /// nothing answers <c>401</c> to every agent, and nothing but this mapping can reach the hub's
    /// builder to say otherwise. It weakens nothing — <see cref="DashboardAgentHub.OnConnectedAsync" />
    /// checks the token before any hub method can run. With a policy set, that policy stands instead.
    /// </para>
    /// </remarks>
    private static void MapAgentHub(IEndpointRouteBuilder builder, QuartzDashboardOptions options, string dashboardPath)
    {
        if (options.Agents is not { } agents)
        {
            return;
        }

        HubEndpointConventionBuilder agentHub = builder.MapHub<DashboardAgentHub>(dashboardPath + AgentProtocol.HubPath)
            .DisableAntiforgery();

        if (!string.IsNullOrWhiteSpace(agents.AuthorizationPolicy))
        {
            agentHub.RequireAuthorization(agents.AuthorizationPolicy);
        }
        else if (agents.Tokens.HasAny)
        {
            agentHub.AllowAnonymous();
        }

        QuartzEndpointMarker marker = new(AgentHubSurface, AgentHubRemedies, authorizedByOptions: agents.Tokens.HasAny);
        agentHub.Add(endpointBuilder => endpointBuilder.Metadata.Add(marker));
    }

    private static bool IsDashboardPage(EndpointBuilder endpointBuilder)
    {
        return GetComponentType(endpointBuilder)?.Assembly == typeof(QuartzDashboardApp).Assembly;
    }

    private static Type? GetComponentType(EndpointBuilder endpointBuilder)
    {
        foreach (object metadata in endpointBuilder.Metadata)
        {
            if (metadata is ComponentTypeMetadata componentTypeMetadata)
            {
                return componentTypeMetadata.Type;
            }
        }

        return null;
    }

    private static readonly FileExtensionContentTypeProvider ContentTypeProvider = new();

    private static readonly string[] GetAndHeadMethods = ["GET", "HEAD"];

    private static RouteHandlerBuilder MapDashboardStaticAssets(IEndpointRouteBuilder builder, string pathPrefix)
    {
        string pattern = pathPrefix.Length == 0
            ? "_content/Quartz.Dashboard/{**path}"
            : pathPrefix + "/_content/Quartz.Dashboard/{**path}";

        return builder.MapMethods(pattern, GetAndHeadMethods, async (HttpContext context, string path) =>
        {
            var env = context.RequestServices.GetRequiredService<IWebHostEnvironment>();
            string assetPath = $"_content/Quartz.Dashboard/{path}";
            var fileInfo = env.WebRootFileProvider.GetFileInfo(assetPath);
            if (!fileInfo.Exists)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            if (!ContentTypeProvider.TryGetContentType(path, out var contentType))
            {
                contentType = "application/octet-stream";
            }

            // Key the ETag cache by the resolved physical path (canonical, not the request path);
            // a non-physical provider yields null, which disables caching rather than caching under
            // attacker-controlled input
            await WriteFileAsync(context, fileInfo, contentType, etagCacheKey: fileInfo.PhysicalPath).ConfigureAwait(false);
        }).ExcludeFromDescription();
    }

    private static readonly Lazy<IFileProvider?> FrameworkScriptFallbackProvider = new(static () =>
    {
        try
        {
            // .NET 8 and 9 embed blazor.web.js into Microsoft.AspNetCore.Components.Endpoints; this is
            // the same source the framework-owned /_framework/blazor.web.js endpoint serves it from
            return new ManifestEmbeddedFileProvider(typeof(RazorComponentsEndpointRouteBuilderExtensions).Assembly);
        }
        catch (Exception)
        {
            // .NET 10+ ships the script as a static web asset instead of an embedded manifest, so the
            // provider cannot be constructed; the WebRootFileProvider lookup and the root-endpoint
            // forwarding cover those hosts. Any failure must yield null rather than escape the Lazy
            // factory, which would cache the exception and rethrow it on every later access.
            return null;
        }
    });

    private static IEndpointConventionBuilder MapDashboardFrameworkScript(IEndpointRouteBuilder builder, string dashboardPath)
    {
        const string scriptPath = "/_framework/blazor.web.js";
        return builder.MapMethods(dashboardPath + scriptPath, GetAndHeadMethods, async (HttpContext context) =>
        {
            var env = context.RequestServices.GetRequiredService<IWebHostEnvironment>();
            IFileInfo fileInfo = env.WebRootFileProvider.GetFileInfo("_framework/blazor.web.js");
            if (!fileInfo.Exists && FrameworkScriptFallbackProvider.Value is { } fallbackProvider)
            {
                fileInfo = fallbackProvider.GetFileInfo("_framework/blazor.web.js");
            }

            if (fileInfo.Exists)
            {
                // parity with the framework-owned script endpoint
                context.Response.Headers.CacheControl = "no-cache";
                // the embedded provider exposes no physical path, so fall back to a fixed logical key
                await WriteFileAsync(context, fileInfo, "text/javascript", etagCacheKey: fileInfo.PhysicalPath ?? "_framework/blazor.web.js").ConfigureAwait(false);
                return;
            }

            // .NET 10+ hosts serve the script through MapStaticAssets endpoints rather than the web
            // root or an embedded manifest; forward to the framework-owned root endpoint when present
            if (!await TryForwardToRootEndpointAsync(context, scriptPath).ConfigureAwait(false))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
            }
        }).ExcludeFromDescription();
    }

    private static IEndpointConventionBuilder MapDashboardOpaqueRedirect(IEndpointRouteBuilder builder, string dashboardPath)
    {
        // The framework emits enhanced-navigation redirects as URLs relative to the document base,
        // which the dashboard-rooted <base href> resolves under the dashboard path; forward those
        // requests to the framework-owned root endpoint so the redirect flow completes (#3134)
        const string redirectPath = "/_framework/opaque-redirect";
        return builder.MapGet(dashboardPath + redirectPath, async (HttpContext context) =>
        {
            if (!await TryForwardToRootEndpointAsync(context, redirectPath).ConfigureAwait(false))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
            }
        }).ExcludeFromDescription();
    }

    /// <summary>
    /// The host's own files in <paramref name="folder" />, <c>_framework</c> or <c>_content</c>, under the dashboard
    /// path: whatever the host serves at <c>/{folder}/{file}</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The dashboard-rooted <c>&lt;base href&gt;</c> sends every relative request under the dashboard path, and Blazor
    /// imports each JS initializer the page lists relative to it. A failed import stops <c>Blazor.start</c>, so the
    /// circuit never starts. The page lists the initializer of every Razor class library the host references,
    /// <c>_content/{Package}/{Package}.&lt;hash&gt;.lib.module.js</c>, because Blazor loads those into every Blazor app
    /// in the process (#4553). A host built in Debug with the .NET 11 SDK also lists the SDK's hot-reload initializer,
    /// <c>_framework/Microsoft.NET.Sdk.BlazorWeb.HotReload.&lt;hash&gt;.lib.module.js</c> (<c>DotNetWatch</c> before
    /// 11.0.100), which imports its siblings relative to itself (#4224). Forwarding whatever the host serves covers
    /// these and any later file without naming them. <c>blazor.web.js</c>, <c>opaque-redirect</c> and the dashboard's
    /// own <c>_content/Quartz.Dashboard</c> keep their own endpoints, which win by route precedence.
    /// </para>
    /// <para>
    /// These are the host's files, so the dashboard serves them only to a visitor the host would serve them to at the
    /// root. An endpoint whose route is exactly <c>/{folder}/{file}</c>, and that answers the request's method, runs
    /// once its own authorization admits the visitor: what the endpoint states, or the host's <c>FallbackPolicy</c> when
    /// it states nothing and does not allow anonymous. Without such an endpoint, as in a host that serves static web
    /// assets with <c>UseStaticFiles</c>, the file in the web root under <paramref name="folder" /> is served to a
    /// visitor the <c>FallbackPolicy</c> admits. That is stricter than such a host's root, where <c>UseStaticFiles</c>
    /// before <c>UseAuthorization</c> serves the web root to anyone, but the dashboard cannot see the pipeline's order
    /// and takes the stricter answer. A refusal is a 404, and so is a file the host does not have and a path that could
    /// leave <paramref name="folder" />.
    /// </para>
    /// </remarks>
    private static RouteHandlerBuilder MapDashboardHostFiles(IEndpointRouteBuilder builder, string dashboardPath, string folder)
    {
        return builder.MapMethods(dashboardPath + "/" + folder + "/{**file}", GetAndHeadMethods, async (HttpContext context, string file) =>
        {
            if (file.Length == 0
                || file[0] == '/'
                || file.Contains("..", StringComparison.Ordinal)
                || file.Contains('\\', StringComparison.Ordinal)
                || file.Contains('\0', StringComparison.Ordinal))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            string rootPath = "/" + folder + "/" + file;
            if (await TryForwardToRootEndpointAsync(context, rootPath, enforceRootAuthorization: true).ConfigureAwait(false))
            {
                return;
            }

            IWebHostEnvironment env = context.RequestServices.GetRequiredService<IWebHostEnvironment>();
            IFileInfo fileInfo = env.WebRootFileProvider.GetFileInfo(folder + "/" + file);
            if (!fileInfo.Exists
                || fileInfo.IsDirectory
                || !await IsAdmittedAsync(context, rootPath, rootEndpoint: null).ConfigureAwait(false))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            if (!ContentTypeProvider.TryGetContentType(file, out string? contentType))
            {
                contentType = "application/octet-stream";
            }

            await WriteFileAsync(context, fileInfo, contentType, etagCacheKey: fileInfo.PhysicalPath).ConfigureAwait(false);
        }).ExcludeFromDescription();
    }

    /// <summary>
    /// Runs the host's own endpoint for <paramref name="rootPath" /> in place of the mirrored request, and says whether
    /// it answered the request, served or refused.
    /// </summary>
    /// <param name="context">The mirrored request.</param>
    /// <param name="rootPath">The absolute path the host serves the file at.</param>
    /// <param name="enforceRootAuthorization">
    /// Whether the endpoint's own authorization decides first, a refusal answering 404, as it does for the host's files
    /// (<see cref="MapDashboardHostFiles" />). The framework script and the opaque redirect are the framework's own,
    /// which the dashboard serves to any visitor of its own.
    /// </param>
    private static async Task<bool> TryForwardToRootEndpointAsync(HttpContext context, string rootPath, bool enforceRootAuthorization = false)
    {
        var dataSource = context.RequestServices.GetRequiredService<EndpointDataSource>();
        RouteEndpoint? rootEndpoint = null;
        foreach (Endpoint endpoint in dataSource.Endpoints)
        {
            if (endpoint is RouteEndpoint { RequestDelegate: not null } routeEndpoint)
            {
                string? rawText = routeEndpoint.RoutePattern.RawText;
                if (rawText is not null
                    && (rootPath.Equals(rawText, StringComparison.OrdinalIgnoreCase)
                        || (rawText.Length == rootPath.Length - 1 && rootPath.EndsWith(rawText, StringComparison.OrdinalIgnoreCase)))
                    && AnswersMethod(routeEndpoint, context.Request.Method))
                {
                    rootEndpoint = routeEndpoint;
                    break;
                }
            }
        }

        if (rootEndpoint is null)
        {
            return false;
        }

        if (enforceRootAuthorization && !await IsAdmittedAsync(context, rootPath, rootEndpoint).ConfigureAwait(false))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return true;
        }

        // Handlers resolve content from the request path and the endpoint metadata, so both must
        // describe the root endpoint while its delegate runs
        PathString originalPath = context.Request.Path;
        Endpoint? originalEndpoint = context.GetEndpoint();
        context.Request.Path = rootPath;
        context.SetEndpoint(rootEndpoint);
        try
        {
            await rootEndpoint.RequestDelegate!(context).ConfigureAwait(false);
        }
        finally
        {
            context.Request.Path = originalPath;
            context.SetEndpoint(originalEndpoint);
        }

        return true;
    }

    /// <summary>Whether <paramref name="endpoint" /> is matched for <paramref name="method" />: no method metadata means any.</summary>
    private static bool AnswersMethod(Endpoint endpoint, string method)
    {
        return endpoint.Metadata.GetMetadata<IHttpMethodMetadata>() is not { } methods
            || methods.HttpMethods.Contains(method, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Whether the host's authorization admits this request to <paramref name="rootEndpoint" />, as <c>UseAuthorization</c>
    /// decides it for a request to <paramref name="rootPath" />: anyone where the endpoint allows anonymous, else by the
    /// policy <see cref="PolicyOfAsync" /> names. With no endpoint, a file of the web root, that is the
    /// <c>FallbackPolicy</c>. Evaluated, never challenged: a refusal is the caller's 404.
    /// </summary>
    /// <remarks>
    /// The middleware passes the <see cref="HttpContext" /> as the resource, while the request's path and endpoint are the
    /// root's own, and a host's handler may read both. So they describe the root request while the policy is evaluated,
    /// as they do while the root endpoint's delegate runs, and are restored whatever happens.
    /// </remarks>
    private static async Task<bool> IsAdmittedAsync(HttpContext context, string rootPath, Endpoint? rootEndpoint)
    {
        if (rootEndpoint?.Metadata.GetMetadata<IAllowAnonymous>() is not null)
        {
            return true;
        }

        IAuthorizationPolicyProvider? provider = context.RequestServices.GetService<IAuthorizationPolicyProvider>();
        IPolicyEvaluator? evaluator = context.RequestServices.GetService<IPolicyEvaluator>();
        if (provider is null || evaluator is null)
        {
            // No authorization services, so nothing enforces a fallback; an endpoint that asks for authorization cannot
            // be judged here and is not served.
            return !StatesAuthorization(rootEndpoint);
        }

        PathString originalPath = context.Request.Path;
        Endpoint? originalEndpoint = context.GetEndpoint();
        context.Request.Path = rootPath;
        context.SetEndpoint(rootEndpoint);
        try
        {
            AuthorizationPolicy? policy = await PolicyOfAsync(provider, rootEndpoint).ConfigureAwait(false);
            if (policy is null)
            {
                return true;
            }

            AuthenticateResult authentication = await evaluator.AuthenticateAsync(policy, context).ConfigureAwait(false);
            PolicyAuthorizationResult authorization = await evaluator.AuthorizeAsync(policy, authentication, context, resource: context).ConfigureAwait(false);
            return authorization.Succeeded;
        }
        finally
        {
            context.Request.Path = originalPath;
            context.SetEndpoint(originalEndpoint);
        }
    }

    /// <summary>
    /// The policy <c>UseAuthorization</c> holds a request to <paramref name="endpoint" /> to: what the endpoint states,
    /// combined, with the requirements an attribute states about itself joining it, or the <c>FallbackPolicy</c> when it
    /// states nothing. <see langword="null" /> when there is nothing to hold it to.
    /// </summary>
    private static async Task<AuthorizationPolicy?> PolicyOfAsync(IAuthorizationPolicyProvider provider, Endpoint? endpoint)
    {
        if (!StatesAuthorization(endpoint))
        {
            return await provider.GetFallbackPolicyAsync().ConfigureAwait(false);
        }

        EndpointMetadataCollection metadata = endpoint.Metadata;
        AuthorizationPolicy? policy = await AuthorizationPolicy.CombineAsync(
                provider,
                metadata.GetOrderedMetadata<IAuthorizeData>(),
                metadata.GetOrderedMetadata<AuthorizationPolicy>())
            .ConfigureAwait(false);

        IAuthorizationRequirement[] requirements =
        [
            .. metadata.GetOrderedMetadata<IAuthorizationRequirementData>().SelectMany(static data => data.GetRequirements())
        ];
        if (requirements.Length == 0)
        {
            return policy;
        }

        AuthorizationPolicy stated = new AuthorizationPolicyBuilder().AddRequirements(requirements).Build();
        return policy is null ? stated : AuthorizationPolicy.Combine(policy, stated);
    }

    /// <summary>Whether <paramref name="endpoint" /> says anything about authorization beyond allowing anonymous.</summary>
    private static bool StatesAuthorization([NotNullWhen(true)] Endpoint? endpoint)
    {
        return endpoint is not null
            && (endpoint.Metadata.GetMetadata<IAuthorizeData>() is not null
                || endpoint.Metadata.GetMetadata<AuthorizationPolicy>() is not null
                || endpoint.Metadata.GetMetadata<IAuthorizationRequirementData>() is not null);
    }

    private static readonly ConcurrentDictionary<string, (long Length, DateTimeOffset LastModified, EntityTagHeaderValue ETag)> ETagCache = new();

    private static async Task WriteFileAsync(HttpContext context, IFileInfo fileInfo, string contentType, string? etagCacheKey)
    {
        // Stable validator so browsers can revalidate with If-None-Match and get a 304
        // instead of re-downloading the body on every full page load
        EntityTagHeaderValue etag = await GetETagAsync(fileInfo, etagCacheKey, context.RequestAborted).ConfigureAwait(false);
        context.Response.Headers.ETag = etag.ToString();

        foreach (EntityTagHeaderValue requestTag in context.Request.GetTypedHeaders().IfNoneMatch)
        {
            // RFC 9110: "*" matches any current representation
            if (EntityTagHeaderValue.Any.Equals(requestTag) || requestTag.Compare(etag, useStrongComparison: false))
            {
                context.Response.StatusCode = StatusCodes.Status304NotModified;
                return;
            }
        }

        context.Response.ContentType = contentType;
        context.Response.ContentLength = fileInfo.Length;

        if (HttpMethods.IsHead(context.Request.Method))
        {
            return;
        }

        await context.Response.SendFileAsync(fileInfo, context.RequestAborted).ConfigureAwait(false);
    }

    private static async ValueTask<EntityTagHeaderValue> GetETagAsync(IFileInfo fileInfo, string? cacheKey, CancellationToken cancellationToken)
    {
        // The cache is keyed by a canonical identity supplied by the caller (the file's physical
        // path, or a fixed logical key for embedded content) — never the request path, so an
        // unauthenticated client cannot grow it without bound by requesting the same file under many
        // non-canonical path variants (casing, duplicate slashes) that all resolve to one file.
        // The ETag itself is content-derived so identical files validate identically across machines
        // and restarts (the embedded provider stamps LastModified from the assembly file's write
        // time); Length + LastModified only guard the per-process cache entry.
        if (cacheKey is not null
            && ETagCache.TryGetValue(cacheKey, out var cached)
            && cached.Length == fileInfo.Length
            && cached.LastModified == fileInfo.LastModified)
        {
            return cached.ETag;
        }

        byte[] hash;
        Stream stream = fileInfo.CreateReadStream();
        await using (stream.ConfigureAwait(false))
        {
            hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        }

        var etag = new EntityTagHeaderValue($"\"{Convert.ToHexString(hash)}\"");
        if (cacheKey is not null)
        {
            ETagCache[cacheKey] = (fileInfo.Length, fileInfo.LastModified, etag);
        }

        return etag;
    }
}
