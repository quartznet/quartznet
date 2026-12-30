---
title: Put it in your application
description: Make the dashboard part of your admin app, with a way back, or inside your own Blazor layout.
---

There are two ways to make the dashboard part of an app that already has pages:

| | Beside your pages | Inside your Blazor layout |
|---|---|---|
| Choose it | Almost always | When it must have your app's menu and header |
| Works with | Any ASP.NET Core app | Blazor Server apps |
| Address | Any path | `/quartz` only |
| Look | The dashboard's own | The dashboard's pages in your layout |

## Beside your pages

Give the dashboard a path of its own and a link back to your app (4.10 and later for the link):

<!-- snippet: sample_dashboard_embed_application -->
```csharp
builder.Services.AddQuartzDashboard(options =>
{
    options.AuthorizationPolicy = "SchedulerAdmins";
    options.DashboardPath = "/admin/scheduler";
    options.ApplicationPath = "/admin";       // where "Back to Acme admin" leads
    options.ApplicationName = "Acme admin";   // also ends every tab title
});
```
<!-- endSnippet -->

Then map it as in [Set up the dashboard](index.md), and link to `/admin/scheduler` from your menu.

- The first row of the sidebar reads *Back to Acme admin*. Without a name, it reads *Back to application*.
- `ApplicationPath` is a path in your app or a full `http` or `https` address.
- Tab titles read *Jobs · Quartz.NET · Acme admin*.

:::caution[Blazor apps need a custom path]
If your app calls `MapRazorComponents` itself, do not map the dashboard at the default `/quartz` this way. Both would then use `/_blazor`, and pages stop responding. Any other path works, from 4.10.1 on. Earlier versions break some of your app's own `/_framework` addresses.
:::

## Inside your Blazor layout

Your app renders the dashboard's pages as if they were its own. Register both:

<!-- snippet: sample_dashboard_embed_layout_services -->
```csharp
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddQuartzDashboard(options =>
    options.AuthorizationPolicy = "SchedulerAdmins");
```
<!-- endSnippet -->

Pass your app's Razor components to `MapQuartzDashboard`:

<!-- snippet: sample_dashboard_embed_layout -->
```csharp
app.UseAntiforgery();
app.MapStaticAssets();

RazorComponentsEndpointConventionBuilder blazor = app
    .MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.MapQuartzDashboard(blazor);
```
<!-- endSnippet -->

Then tell your router about the pages:

```razor title="Routes.razor"
<Router AppAssembly="typeof(App).Assembly"
        AdditionalAssemblies="new[] { typeof(Quartz.Dashboard.Components.QuartzDashboardApp).Assembly }">
    ...
</Router>
```

Without this, a page appears for a moment and is then replaced by *not found*.

Last, link the dashboard's stylesheet in the `<head>` of your app (4.11 and later):

```razor title="App.razor"
<link rel="stylesheet" href="_content/Quartz.Dashboard/css/quartz-dashboard.css" />
```

Without this, the pages have no styles. It changes nothing on your own pages.

If your pages scroll behind a header of your app, as in the Blazor template, set the header's height in your own stylesheet. The Agenda's selection bar and the Timeline's hours then stop under it, not behind it:

```css title="app.css"
:root {
    --qz-sticky-top: 3.5rem;
}
```

What is different here:

- **The path is fixed.** Another `DashboardPath` stops the app at startup.
- **The sidebar, header and link back are not drawn.** Link to the [pages](pages.md) from your own menu.
- **There is no scheduler picker.** The dashboard selects a scheduler the visitor may see, normally the first one (4.11 and later). Choose another one on the Schedulers page. It holds until the page is reloaded.
- **The result of an action shows as a short message** (4.11 and later).
- **The pages are light or dark as your app is** (4.11 and later). They follow the CSS `color-scheme` that your app sets around them, for example with Bootstrap's `data-bs-theme="dark"`. If it sets none, they are light. With `color-scheme: light dark` they follow the visitor's system. A theme that the visitor chose in a dashboard on the same host still wins.
- **The connection and static files are your app's.** Its authorization applies to them, not that of the dashboard. The pages [check the dashboard's policy](#who-may-open-the-pages) themselves.
- **There is no *not authorized* page** for a scheduler a visitor may not see. The dashboard still refuses to read or change it. Do not link visitors to such a scheduler.

### Who may open the pages

The dashboard's policy applies to a page whichever way the visitor gets to it, by its address or by a link inside your app (4.10.2 and later). It is what you set with `AuthorizationPolicy`, with `RequireAuthorization()` on what `MapQuartzDashboard` returns, or with your app's `FallbackPolicy`. Others see *Not authorized*.

The pages run in your app's Blazor connection, where there is no request. Write a policy that needs only the visitor's roles and claims, because one that needs more refuses everyone:

- The visitor is the one your app's default authentication scheme signs in. Schemes that the policy names are not used.
- A handler gets no `HttpContext`: `context.Resource` is `null`.
- Pages that your app's router knows but nothing maps open only if `AuthorizationPolicy` or your `FallbackPolicy` admits the visitor. `MapQuartzDashboard` maps them, and so does `AddAdditionalAssemblies` on your Razor components.
- On .NET 11, an `AuthorizeRouteView` in your router asks your `FallbackPolicy` about these pages too, whatever the dashboard's own policy is. A visitor it refuses sees your router's `<NotAuthorized>` content, also when the dashboard is mapped with `AllowAnonymous()`.

## When a visitor signs out

When the visitor of an open page changes, the dashboard asks its policy again (4.11 and later). This applies to both ways above. If the policy refuses the new visitor, the page is replaced by *Not authorized*, stops updating, and can no longer read or change anything.

An open page is a Blazor connection. It learns of a sign-out, or of a role that was taken away, only when your app's `AuthenticationStateProvider` reports it. The provider that Blazor registers reports a visitor only when the connection starts or returns. To have open pages checked at an interval, derive one from [`RevalidatingServerAuthenticationStateProvider`](https://learn.microsoft.com/dotnet/api/microsoft.aspnetcore.components.server.revalidatingserverauthenticationstateprovider) and register it as a scoped `AuthenticationStateProvider`. Apps with ASP.NET Core Identity from the Blazor template have one already.

- Beside your pages, a policy may need the `HttpContext` or an authentication scheme of its own. It decides when the page is loaded, and that holds while the visitor stays the same. It refuses another visitor until they load the page again. On .NET 11, when that policy is your `FallbackPolicy`, a lost connection does not come back and the visitor has to load the page again. This is [a bug in ASP.NET Core](https://github.com/dotnet/aspnetcore/issues/69624).
- A visitor whose name, roles or other claims change counts as another one. Their page starts again if the policy admits them, with a scheduler of their own selected.
- After a page was opened, calls to `IQuartzApiClient` from your own components in the same connection are held to the policy too. A refused call throws `UnauthorizedAccessException`.

## Open it without a sign-in

If your app has a `FallbackPolicy`, `AllowAnonymous()` on the [dashboard](index.md#when-the-app-refuses-to-start) is not enough:

- At `/quartz`, also call `app.MapStaticAssets().AllowAnonymous()`. The policy blocks your app's files otherwise.
- **On .NET 11, an open page does not come back after a lost connection.** The visitor has to load it again. [A bug in ASP.NET Core](https://github.com/dotnet/aspnetcore/issues/69624) applies the policy to the connection. To avoid it, put the dashboard in an app without a `FallbackPolicy`.
- **Inside your own Blazor layout, the policy also blocks the connection**, because that is your app's. Only `AllowAnonymous()` on your app's `MapRazorComponents` opens it, and that also opens every page that only your `FallbackPolicy` protects. Map the dashboard at a path of its own instead.

## Show data from somewhere else

The pages read everything through [](api:Quartz.Dashboard.Services.IQuartzApiClient). Register your own implementation before `AddQuartzDashboard()`, and the pages use that. You rarely need it: [other processes](remote.md) and [databases](database.md) are supported already.

- Throw `KeyNotFoundException` for a scheduler, job, trigger or calendar that does not exist. The page then says *not found*.
- Members added in later 4.x releases have a default implementation, so your class still compiles. Most defaults say that the data is not available, and the page leaves it out.
- Return `ExecutionLimitsDto.CannotReport` when you do not know the limits.

## Next

- [Set up the dashboard](index.md)
- [Dashboard pages](pages.md): the addresses to link to
- [Secure the dashboard, HTTP API and MCP](../operations/security.md)
