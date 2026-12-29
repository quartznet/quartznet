using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.Web;

using Quartz.Dashboard.Components;

namespace Quartz.Tests.AspNetCore.Dashboard.Support;

/// <summary>
/// Root component standing in for a host application's App component.
/// </summary>
public sealed class TestHostApp : ComponentBase;

/// <summary>
/// A routable host application page outside the dashboard.
/// </summary>
[Route("/host-page")]
public sealed class TestHostPage : ComponentBase;

/// <summary>
/// A host application's App component as the Blazor Web App template writes it, with the dashboard's assembly in its
/// router as the documentation asks: a document whose head is a <see cref="HeadOutlet" /> and whose body is the routes,
/// both interactive on the server.
/// </summary>
public sealed class TestHostDocument : ComponentBase
{
    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        builder.AddMarkupContent(0, "<!DOCTYPE html>");
        builder.OpenElement(1, "html");
        builder.OpenElement(2, "head");
        builder.OpenComponent<HeadOutlet>(3);
        builder.AddComponentRenderMode(RenderMode.InteractiveServer);
        builder.CloseComponent();
        builder.CloseElement();
        builder.OpenElement(4, "body");
        builder.OpenComponent<TestHostRoutes>(5);
        builder.AddComponentRenderMode(RenderMode.InteractiveServer);
        builder.CloseComponent();
        builder.CloseElement();
        builder.CloseElement();
    }
}

/// <summary>
/// A document's <see cref="HeadOutlet" /> and, after it, what the document's body renders, for a component test about
/// the title the page sets: bUnit renders a <c>&lt;title&gt;</c> where the outlet is. No <c>&lt;head&gt;</c> element
/// around it: bUnit parses the markup as a body's, where one hides what follows it from <c>Find</c>.
/// </summary>
public sealed class TestHeadAndBody : ComponentBase
{
    [Parameter]
    public RenderFragment? ChildContent { get; set; }

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        builder.OpenComponent<HeadOutlet>(0);
        builder.CloseComponent();
        builder.AddContent(1, ChildContent);
    }
}

/// <summary>
/// The host application's <c>Routes.razor</c>: its own pages and the dashboard's, under the application's layout.
/// </summary>
public sealed class TestHostRoutes : ComponentBase
{
    /// <summary>
    /// Whether the pages are opened by an <see cref="AuthorizeRouteView" />, as in an application with accounts: it draws
    /// the page again each time the authentication state cascades.
    /// </summary>
    [Parameter]
    public bool Authorizes { get; set; }

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        builder.OpenComponent<Router>(0);
        builder.AddComponentParameter(1, nameof(Router.AppAssembly), typeof(TestHostRoutes).Assembly);
        builder.AddComponentParameter(2, nameof(Router.AdditionalAssemblies), new[] { typeof(QuartzDashboardApp).Assembly });
        builder.AddComponentParameter(3, nameof(Router.Found), (RenderFragment<RouteData>) (routeData => found =>
        {
            if (Authorizes)
            {
                found.OpenComponent<AuthorizeRouteView>(0);
            }
            else
            {
                found.OpenComponent<RouteView>(1);
            }

            found.AddComponentParameter(2, nameof(RouteView.RouteData), routeData);
            if (Authorizes)
            {
                found.AddComponentParameter(3, nameof(AuthorizeRouteView.NotAuthorized), (RenderFragment<AuthenticationState>) (_ => refused =>
                {
                    refused.OpenElement(0, "p");
                    refused.AddAttribute(1, "data-refused", routeData.PageType.FullName);
                    refused.CloseElement();
                }));
            }

            found.CloseComponent();
        }));
        builder.CloseComponent();
    }
}
